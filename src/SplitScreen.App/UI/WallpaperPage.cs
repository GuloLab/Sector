using SplitScreen.App.Native;
using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.App.UI;

/// <summary>Fonds d'écran : choisir des écrans sur la carte, puis leur image. Chaque changement s'applique aussitôt.</summary>
internal sealed class WallpaperPage : Page
{
    private const string Pattern = "*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic;*.avif";
    private static readonly int[] Units = [1, 60, 1440];

    private readonly ToggleSwitch _enabled, _extend;
    private readonly InfoBar _msg = Message(), _keyMsg = Message();
    private readonly FluentButton _takeBack, _pause;
    private readonly SettingRow _profileRow;
    private readonly CardPanel _screensCard, _imageCard, _showCard;
    private readonly List<CardPanel> _advancedCards = new();
    private readonly WallpaperMap _map;
    private readonly ComboBox _profile, _unit, _shown, _when, _workspace, _target;
    private readonly ListBox _paths, _triggers;
    private readonly Control _pathButtons, _shownRow, _from, _to;
    private readonly Label _pathHint, _onlineInfo;
    private readonly TextBox _address;
    private readonly InfoBar _onlineMsg = Message();
    private readonly Control _retryRow;
    private readonly FluentButton _up, _down, _deleteProfile, _unhide;
    private readonly NumericUpDown _every;
    private readonly TimeBox _at;
    private readonly LinkLabel _advanced;
    /// <summary>Un réglage de la surface choisie → son contrôle. Chaque ligne y ajoute le sien.</summary>
    private readonly List<Action<WallpaperSurface>> _sync = new();
    private bool _showAdvanced, _asking, _rendering, _again, _extended;
    private List<string> _shownFiles = new();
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
        _profile = Combo([], i => Cmd.SelectWallpaperProfile(Cfg.Profiles[i].Name));
        _profileRow = Add(main, new SettingRow(L.T("Profil"), L.T("Un profil regroupe tous les réglages de cette page."), _profile));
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
        _extend = Toggle(v => Edit(s => s.PerZone &= !v, v), L.T("Une seule image étendue sur ces écrans"));
        Add(_screensCard, new SettingRow(L.T("Une seule image étendue sur ces écrans"), L.T("Sinon, chaque écran a la sienne."), _extend));
        var zones = Toggle(v => Edit(s => s.PerZone = v, v ? false : null), L.T("Une image par zone"));
        Add(_screensCard, new SettingRow(L.T("Une image par zone"), L.T("La première zone reçoit la première image, et ainsi de suite."), zones));
        _sync.Add(s => zones.Checked = s.PerZone);
        Add(root, _screensCard);

        // ── Image ──
        _imageCard = Card(L.T("2. Choisissez l'image"));
        Choice(_imageCard, L.T("Contenu"), null, [L.T("Images"), L.T("Dossiers"), L.T("Couleur unie"), L.T("Dégradé"), L.T("Image d'une adresse web"), L.T("Image du jour de la NASA")], s => (int)s.Source, (s, i) => s.Source = (WallpaperSource)i);
        _pathHint = Add(_imageCard, Hint(""));
        _address = new TextBox { Width = 380, MaxLength = 2000, PlaceholderText = "https://", AccessibleName = L.T("Adresse de l'image"), RightToLeft = RightToLeft.No };
        _address.Leave += (_, _) => SetAddress();
        _address.KeyDown += (_, e) => { if (e.KeyCode == System.Windows.Forms.Keys.Enter) { e.SuppressKeyPress = true; SetAddress(); } };
        Setting(_imageCard, L.T("Adresse de l'image"), L.T("Entrée : valider."), new FieldFrame(_address), s => { if (!_address.Focused) _address.Text = s.Address; }, s => s.Source == WallpaperSource.Web, divider: true);
        _onlineInfo = Add(_imageCard, Hint(""));
        _onlineInfo.UseMnemonic = false; // titre et crédit viennent d'Internet
        Add(_imageCard, _onlineMsg);
        _retryRow = Add(_imageCard, Row(Btn(L.T("Réessayer maintenant"), () => Ctx.Wallpaper.RetryOnline(Surface), glyph: Glyphs.Refresh)));
        _sync.Add(ShowOnline);
        _paths = Add(_imageCard, Box(L.T("Images ou dossiers choisis"), 92));
        _paths.SelectedIndexChanged += (_, _) => PathButtons();
        _up = Btn(L.T("Monter"), () => Reorder(-1));
        _down = Btn(L.T("Descendre"), () => Reorder(1));
        _pathButtons = Add(_imageCard, Row(Btn(L.T("Ajouter…"), Browse, primary: true, glyph: Glyphs.Add), Btn(L.T("Retirer"), Remove, glyph: Glyphs.Delete), _up, _down));
        Switch(_imageCard, L.T("Inclure les sous-dossiers"), null, s => s.Subfolders, (s, v) => s.Subfolders = v, IsFolder);
        Colors(_imageCard, L.T("Couleurs"), s => s.Colors, s => !WallpaperLogic.HasImage(s), s => s.Source == WallpaperSource.Gradient);
        Choice(_imageCard, L.T("Ajustement"), L.T("« Remplir » rogne ce qui dépasse ; « Image entière » peut laisser des bandes."),
            [L.T("Remplir l'écran"), L.T("Image entière"), L.T("Étirer"), L.T("Centrer"), L.T("Mosaïque")], s => (int)s.Fit, (s, i) => s.Fit = (WallpaperFit)i, WallpaperLogic.HasImage);
        Add(root, _imageCard);

        // ── Diaporama ──
        _showCard = Card(L.T("3. Diaporama"));
        _shown = Combo([], _ => { });
        _shownRow = Add(_showCard, new SettingRow(L.T("Image affichée"), null, _shown, divider: false));
        _pause = Btn("", () => Ctx.Wallpaper.SetPaused(!Ctx.Wallpaper.Paused));
        Add(_showCard, Row(Btn(L.T("Image précédente"), () => Ctx.Wallpaper.Step(-1)), Btn(L.T("Image suivante"), () => Ctx.Wallpaper.Step(1)), _pause));
        _unhide = Btn("", Cmd.ClearExcludedWallpapers);
        Add(_showCard, Row(Btn(L.T("Ouvrir l'emplacement"), () => OnShown(Cmd.OpenWallpaperFolder)), Btn(L.T("Ne plus jamais l'afficher"), () => OnShown(Cmd.ExcludeWallpaper)), _unhide));
        _every = new NumericUpDown { Minimum = 1, Maximum = WallpaperSlideshow.MaxMinutes, Width = 80, Margin = new Padding(0, 4, 8, 0), AccessibleName = L.T("Changer d'image toutes les") };
        _every.ValueChanged += (_, _) => { if (!Loading) SetInterval(); };
        _unit = Combo([L.T("minutes"), L.T("heures"), L.T("jours"), L.T("Chaque jour à")], _ => SetInterval(), 150);
        _unit.AccessibleName = L.T("Unité de l'intervalle");
        _at = new TimeBox(SetInterval);
        var interval = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        interval.Controls.AddRange([_every, _unit, _at]);
        Add(_showCard, new SettingRow(L.T("Changer d'image toutes les"), null, interval));
        _sync.Add(SyncInterval);
        Choice(_showCard, L.T("Ordre des images"), L.T("Au hasard : toutes passent avant qu'une seule ne revienne."), [L.T("Au hasard"), L.T("Par nom, ou l'ordre de la liste"), L.T("Les plus récentes d'abord")],
            s => (int)s.Slideshow.Order, (s, i) => s.Slideshow.Order = (WallpaperOrder)i);
        Switch(_showCard, L.T("Changer aussi au démarrage"), null, s => s.Slideshow.AtStart, (s, v) => s.Slideshow.AtStart = v);
        Switch(_showCard, L.T("Images orientées comme l'écran"), L.T("En hauteur sur un écran en hauteur, en largeur sinon."), s => s.Slideshow.MatchOrientation, (s, v) => s.Slideshow.MatchOrientation = v, IsFolder);
        Number(_showCard, L.T("Largeur minimale des images"), L.T("En pixels ; les images plus petites sont ignorées."), 0, 20000, s => s.Slideshow.MinWidth, (s, v) => s.Slideshow.MinWidth = v, IsFolder);
        Switch(_showCard, L.T("Suspendre pendant un jeu en plein écran"), null, s => s.Slideshow.PauseFullscreen, (s, v) => s.Slideshow.PauseFullscreen = v);
        Switch(_showCard, L.T("Suspendre sur batterie"), null, s => s.Slideshow.PauseBattery, (s, v) => s.Slideshow.PauseBattery = v);
        Switch(_showCard, L.T("Suspendre quand la session est verrouillée"), null, s => s.Slideshow.PauseLocked, (s, v) => s.Slideshow.PauseLocked = v);
        Reset(_showCard, s => s.Slideshow = new());
        Add(root, _showCard);

        _advanced = Link("", () => { _showAdvanced = !_showAdvanced; Reload(); });
        _advanced.Margin = new Padding(0, 8, 0, 8);
        Add(root, Row(_advanced));

        // ── Réglages avancés ──
        var c = Advanced(root, L.T("Cadrage"), WallpaperLogic.HasImage);
        Number(c, L.T("Zoom"), L.T("En pour cent."), 100, 400, s => s.Framing.Zoom, (s, v) => s.Framing.Zoom = v, divider: false);
        Number(c, L.T("Décalage horizontal"), L.T("En pour cent de la largeur ; négatif : vers la gauche."), -100, 100, s => s.Framing.X, (s, v) => s.Framing.X = v);
        Number(c, L.T("Décalage vertical"), L.T("En pour cent de la hauteur ; négatif : vers le haut."), -100, 100, s => s.Framing.Y, (s, v) => s.Framing.Y = v);
        Number(c, L.T("Rotation"), L.T("En degrés, vers la droite."), 0, 359, s => s.Framing.Rotate, (s, v) => s.Framing.Rotate = v);
        Switch(c, L.T("Miroir horizontal"), null, s => s.Framing.FlipX, (s, v) => s.Framing.FlipX = v);
        Switch(c, L.T("Miroir vertical"), null, s => s.Framing.FlipY, (s, v) => s.Framing.FlipY = v);
        Reset(c, s => s.Framing = new());

        c = Advanced(root, L.T("Couleurs de l'image"), WallpaperLogic.HasImage);
        Choice(c, L.T("Rendu"), null, [L.T("Normal"), L.T("Niveaux de gris"), L.T("Sépia"), L.T("Inversé")], s => (int)s.Adjust.Tone, (s, i) => s.Adjust.Tone = (WallpaperTone)i);
        Number(c, L.T("Luminosité"), null, -100, 100, s => s.Adjust.Brightness, (s, v) => s.Adjust.Brightness = v);
        Number(c, L.T("Contraste"), null, -100, 100, s => s.Adjust.Contrast, (s, v) => s.Adjust.Contrast = v);
        Number(c, L.T("Saturation"), null, -100, 100, s => s.Adjust.Saturation, (s, v) => s.Adjust.Saturation = v);
        Number(c, L.T("Force de la teinte"), L.T("En pour cent ; 0 : aucune teinte."), 0, 100, s => s.Adjust.TintStrength, (s, v) => s.Adjust.TintStrength = v);
        FluentButton tint = null!;
        tint = Btn("", () => { if (ColorsEditor.Pick(tint) is { } color) Edit(s => s.Adjust.Tint = color); }, L.T("Teinte"));
        var tintRow = Add(c, new SettingRow(L.T("Teinte"), null, tint));
        _sync.Add(s => { ColorsEditor.Show(tint, s.Adjust.Tint); tintRow.Visible = s.Adjust.TintStrength > 0; });
        Reset(c, s => { var a = new WallpaperAdjust(); (s.Adjust.Tone, s.Adjust.Brightness, s.Adjust.Contrast, s.Adjust.Saturation, s.Adjust.Tint, s.Adjust.TintStrength) = (a.Tone, a.Brightness, a.Contrast, a.Saturation, a.Tint, a.TintStrength); });

        c = Advanced(root, L.T("Effets"));
        Number(c, L.T("Assombrir"), L.T("En pour cent ; rend les icônes du bureau plus lisibles."), 0, 80, s => s.Adjust.Darken, (s, v) => s.Adjust.Darken = v, divider: false);
        Number(c, L.T("Flou"), L.T("En pour cent."), 0, 100, s => s.Adjust.Blur, (s, v) => s.Adjust.Blur = v, WallpaperLogic.HasImage);
        Reset(c, s => (s.Adjust.Darken, s.Adjust.Blur) = (0, 0));

        c = Advanced(root, L.T("Autour de l'image"), WallpaperLogic.HasImage);
        Choice(c, L.T("Remplissage"), L.T("Là où elle ne couvre pas l'écran, ou est transparente."), [L.T("Couleur dominante"), L.T("Couleur unie"), L.T("Dégradé"), L.T("Image floutée")],
            s => (int)s.Backdrop, (s, i) => s.Backdrop = (WallpaperBackdrop)i);
        Colors(c, L.T("Couleurs autour de l'image"), s => s.BackdropColors, s => s.Backdrop is WallpaperBackdrop.Color or WallpaperBackdrop.Gradient, s => s.Backdrop == WallpaperBackdrop.Gradient);
        Reset(c, s => (s.Backdrop, s.BackdropColors) = (default, new()));

        c = Advanced(root, L.T("Image étendue"), s => _extended && s.Source != WallpaperSource.Color);
        var physical = Switch(c, L.T("Même taille réelle sur tous les écrans"), L.T("Image étendue : aligne des écrans de densités différentes. Demande que chaque écran annonce sa taille."), s => s.PhysicalSize, (s, v) => s.PhysicalSize = v, divider: false);
        _sync.Add(_ => physical.Enabled = Ctx.Engine.MonitorStates.Where(m => _map.Chosen.Contains(m.Id)).All(m => m.Info is { MmWidth: > 0, MmHeight: > 0 }));
        Number(c, L.T("Bords entre les écrans"), L.T("Image étendue : largeur en millimètres des deux bords réunis. L'image semble passer derrière."), 0, 200, s => (int)Math.Round(s.BezelMm), (s, v) => s.BezelMm = v);
        Reset(c, s => (s.PhysicalSize, s.BezelMm) = (false, 0));

        c = Advanced(root, L.T("Profils"));
        _deleteProfile = Btn(L.T("Supprimer…"), DeleteProfile, danger: true, glyph: Glyphs.Delete);
        Add(c, Row(Btn(L.T("Nouveau…"), NewProfile, glyph: Glyphs.Add), Btn(L.T("Dupliquer"), () => Cmd.AddWallpaperProfile(Active, Active.Name), glyph: Glyphs.Copy),
            Btn(L.T("Renommer…"), RenameProfile, glyph: Glyphs.Rename), _deleteProfile, Btn(L.T("Exporter…"), Export), Btn(L.T("Importer…"), Import)));
        Keys(c, L.T("Raccourci de ce profil"), () => Active.Name);
        Keys(c, L.T("Raccourci « image suivante »"), () => "");
        Add(c, _keyMsg);

        c = Advanced(root, L.T("Déclencheurs"));
        Add(c, Hint(L.T("Appliquent un profil quand l'état du PC change. Le premier de la liste qui correspond l'emporte ; un profil choisi à la main reste jusqu'au changement suivant.")));
        _triggers = Add(c, Box(L.T("Déclencheurs"), 92));
        void OnTrigger(Action<List<WallpaperTrigger>, int> change) { if (_triggers.SelectedIndex is >= 0 and var i) Cmd.EditWallpaperTriggers(l => change(l, i)); }
        Add(c, Row(Btn(L.T("Retirer"), () => OnTrigger((l, i) => l.RemoveAt(i)), glyph: Glyphs.Delete),
            Btn(L.T("Monter"), () => { OnTrigger((l, i) => Swap(l, i, -1)); Follow(_triggers, -1); }), Btn(L.T("Descendre"), () => { OnTrigger((l, i) => Swap(l, i, 1)); Follow(_triggers, 1); })));
        _when = Combo([L.T("Ces écrans sont branchés"), L.T("Thème clair de Windows"), L.T("Thème sombre de Windows"), L.T("Plage horaire"), L.T("Espace de travail restauré")], _ => Reload());
        Add(c, new SettingRow(L.T("Nouveau déclencheur"), null, _when));
        (_from, _to) = (new TimeBox(() => { }) { Value = new(8, 0) }, new TimeBox(() => { }) { Value = new(20, 0) });
        Add(c, new SettingRow(L.T("De"), null, _from));
        Add(c, new SettingRow(L.T("À"), null, _to));
        _workspace = Combo([], _ => { });
        Add(c, new SettingRow(L.T("Espace de travail"), null, _workspace));
        _target = Combo([], _ => { });
        Add(c, new SettingRow(L.T("Profil à appliquer"), null, _target));
        Add(c, Row(Btn(L.T("Ajouter le déclencheur"), AddTrigger, glyph: Glyphs.Add)));
        Mount(root);
    }

    public override string Key => "wallpaper";
    public override string Title => L.T("Fonds d'écran");
    public override string Glyph => "\uE771";

    private WallpaperConfig Cfg => Ctx.Config.Wallpaper;
    private WallpaperProfile Active => Cfg.Active() ?? new();
    private static bool IsFolder(WallpaperSurface s) => s.Source == WallpaperSource.Folder;

    // ── Lignes de réglages ──

    private CardPanel Advanced(TableLayoutPanel root, string title, Func<WallpaperSurface, bool>? visible = null)
    {
        var card = Add(root, Card(title));
        _advancedCards.Add(card);
        _sync.Add(s => card.Visible = _showAdvanced && visible?.Invoke(s) != false);
        return card;
    }

    private T Setting<T>(CardPanel card, string label, string? hint, T control, Action<WallpaperSurface> show, Func<WallpaperSurface, bool>? visible, bool divider) where T : Control
    {
        var row = Add(card, new SettingRow(label, hint, control, divider));
        _sync.Add(s => { show(s); if (visible is not null) row.Visible = visible(s); });
        return control;
    }

    private ToggleSwitch Switch(CardPanel card, string label, string? hint, Func<WallpaperSurface, bool> get, Action<WallpaperSurface, bool> set, Func<WallpaperSurface, bool>? visible = null, bool divider = true)
    {
        var c = Toggle(v => Edit(s => set(s, v)), label);
        return Setting(card, label, hint, c, s => c.Checked = get(s), visible, divider);
    }

    private void Number(CardPanel card, string label, string? hint, int min, int max, Func<WallpaperSurface, int> get, Action<WallpaperSurface, int> set, Func<WallpaperSurface, bool>? visible = null, bool divider = true)
    {
        var c = new NumericUpDown { Minimum = min, Maximum = max, Width = 80, AccessibleName = label };
        c.ValueChanged += (_, _) => { if (!Loading) Edit(s => set(s, (int)c.Value)); };
        Setting(card, label, hint, c, s => { if (!c.ContainsFocus || c.Value != get(s)) c.Value = Math.Clamp(get(s), min, max); }, visible, divider);
    }

    private void Choice(CardPanel card, string label, string? hint, string[] items, Func<WallpaperSurface, int> get, Action<WallpaperSurface, int> set, Func<WallpaperSurface, bool>? visible = null)
    {
        var c = Combo(items, i => Edit(s => set(s, i)));
        Setting(card, label, hint, c, s => c.SelectedIndex = get(s), visible, divider: card.Controls.Count > 1);
    }

    private void Colors(CardPanel card, string label, Func<WallpaperSurface, WallpaperColors> of, Func<WallpaperSurface, bool> visible, Func<WallpaperSurface, bool> gradient)
    {
        var c = new ColorsEditor(change => Edit(s => change(of(s))));
        Setting(card, label, null, c, s => c.Set(of(s), gradient(s)), visible, divider: true);
    }

    private void Reset(CardPanel card, Action<WallpaperSurface> reset) =>
        Add(card, Row(Btn(L.T("Rétablir les valeurs par défaut"), () => Edit(reset), glyph: Glyphs.Restore)));

    /// <param name="profile">Nom du profil, vide pour « image suivante ».</param>
    private void Keys(CardPanel card, string label, Func<string> profile)
    {
        var box = new HotkeyBox { Width = 260, AccessibleName = label };
        box.CaptureStarted += Cmd.SuspendHotkeys;
        box.CaptureEnded += Cmd.ResumeHotkeys;
        box.Rejected += e => _keyMsg.Show(e, InfoBar.Kind.Warning);
        box.Captured += hk =>
        {
            if (hk is { } h && Cmd.HotkeyConflictsFor(h, null, null, profile()) is { Count: > 0 } conflicts)
            {
                _keyMsg.Show(L.F("{0} Choisissez une autre combinaison.", string.Join(" ", conflicts)), InfoBar.Kind.Warning);
                return;
            }
            _triggers.Focus(); // fin de la capture : les raccourcis sont de nouveau actifs
            Cmd.SetWallpaperHotkey(profile(), hk?.ToString());
            ShowMessage(_keyMsg, hk is { } set ? L.F("Raccourci {0} enregistré.", set) : L.T("Raccourci effacé."), false);
        };
        Add(card, new SettingRow(label, L.T("Retour arrière : aucun raccourci."), new FieldFrame(box)));
        _sync.Add(_ => box.Value = Cmd.WallpaperHotkey(profile()) ?? "");
    }

    private ToggleSwitch Toggle(Action<bool> changed, string accessible)
    {
        var c = new ToggleSwitch { AccessibleName = accessible };
        c.CheckedChanged += (_, _) => { if (!Loading) changed(c.Checked); };
        return c;
    }

    private ComboBox Combo(string[] items, Action<int> changed, int width = 260)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };
        c.Items.AddRange(items);
        c.SelectedIndexChanged += (_, _) => { if (!Loading && c.SelectedIndex >= 0) changed(c.SelectedIndex); };
        return c;
    }

    private static ListBox Box(string accessible, int height) =>
        new() { Height = height, IntegralHeight = false, HorizontalScrollbar = true, AccessibleName = accessible, Margin = new Padding(0, 0, 0, 4), BorderStyle = BorderStyle.FixedSingle };

    /// <summary>Remplace les éléments d'une liste en gardant le choix.</summary>
    private static void Fill(ListControl list, IReadOnlyList<string> items, int? select = null)
    {
        System.Collections.IList now = list is ComboBox combo ? combo.Items : ((ListBox)list).Items;
        int index = select ?? list.SelectedIndex;
        if (!now.Cast<string>().SequenceEqual(items))
        {
            now.Clear();
            foreach (var i in items) now.Add(i);
        }
        list.SelectedIndex = Math.Min(Math.Max(index, items.Count > 0 ? 0 : -1), items.Count - 1);
    }

    private static void Follow(ListBox list, int step)
    {
        if (list.SelectedIndex + step is >= 0 and var i && i < list.Items.Count) list.SelectedIndex = i;
    }

    private static void Swap<T>(List<T> list, int index, int step)
    {
        if (index >= 0 && index < list.Count && index + step >= 0 && index + step < list.Count) (list[index], list[index + step]) = (list[index + step], list[index]);
    }

    private void Edit(Action<WallpaperSurface> change, bool? extend = null) => Cmd.EditWallpaper(_map.Chosen, extend ?? _extended, change);

    // ── Images et dossiers ──

    private WallpaperSurface Surface => _map.Chosen.Count > 0 ? WallpaperLogic.SurfaceOf(Active, _map.Chosen[0]) ?? new() : new();

    /// <summary>L'adresse n'est consultée qu'une fois validée : Entrée, ou en quittant le champ.</summary>
    private void SetAddress()
    {
        var (text, now) = (_address.Text.Trim(), Surface.Address);
        if (WallpaperOnline.Address(text) is { } address) { if (address != now) Edit(s => s.Address = address); }
        else if (text.Length == 0) { if (now.Length > 0) Edit(s => s.Address = ""); }
        else ShowMessage(_onlineMsg, L.T("Cette adresse ne convient pas : elle doit commencer par https:// et ne pas contenir de mot de passe."), true);
    }

    private void ShowOnline(WallpaperSurface s)
    {
        bool online = WallpaperOnline.IsOnline(s);
        var (title, credit, problem, busy) = Ctx.Wallpaper.OnlineStatus(s);
        _onlineInfo.Text = !online ? "" : busy ? L.T("Téléchargement de l'image…") : credit.Length > 0 ? L.F("{0} — Crédit : {1}", title, credit) : title;
        _onlineInfo.Visible = _onlineInfo.Text.Length > 0;
        if (online && !busy && problem.Length > 0) _onlineMsg.Show(problem, InfoBar.Kind.Warning);
        else _onlineMsg.Text = "";
        _retryRow.Visible = online && !busy && problem.Length > 0;
    }

    private static List<string> PathsOf(WallpaperSurface s) => IsFolder(s) ? s.Folders : s.Files;

    private void Browse()
    {
        string[] added;
        if (IsFolder(Surface))
        {
            using var dialog = new FolderBrowserDialog { Description = L.T("Dossiers"), UseDescriptionForTitle = true, Multiselect = true };
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
            added = dialog.SelectedPaths;
        }
        else
        {
            using var dialog = new OpenFileDialog { Title = L.T("Choisissez l'image"), CheckFileExists = true, Multiselect = true, Filter = L.T("Images") + "|" + Pattern };
            if (_paths.SelectedItem is string file && File.Exists(file)) dialog.InitialDirectory = Path.GetDirectoryName(file);
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
            added = dialog.FileNames;
        }
        Edit(s => PathsOf(s).AddRange(added.Except(PathsOf(s), StringComparer.OrdinalIgnoreCase).ToList()));
    }

    private void Remove()
    {
        if (_paths.SelectedItem is string path) Edit(s => PathsOf(s).RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase)));
    }

    private void Reorder(int step)
    {
        int i = _paths.SelectedIndex;
        Edit(s => Swap(PathsOf(s), i, step));
        Follow(_paths, step);
    }

    private void PathButtons() => (_up.Enabled, _down.Enabled) = (_paths.SelectedIndex > 0, _paths.SelectedIndex >= 0 && _paths.SelectedIndex < _paths.Items.Count - 1);

    // ── Diaporama ──

    private void OnShown(Action<string> action) { if (_shown.SelectedIndex >= 0 && _shown.SelectedIndex < _shownFiles.Count) action(_shownFiles[_shown.SelectedIndex]); }

    private void SetInterval()
    {
        int unit = _unit.SelectedIndex, minutes = unit < 3 ? (int)Math.Min(_every.Value * Units[unit], WallpaperSlideshow.MaxMinutes) : 0;
        var at = unit < 3 ? "" : _at.Text;
        Edit(s => { s.Slideshow.At = at; if (minutes > 0) s.Slideshow.Minutes = minutes; });
    }

    private void SyncInterval(WallpaperSurface s)
    {
        var show = s.Slideshow;
        if (WallpaperShow.Time(show.At) is { } at) { _unit.SelectedIndex = 3; _at.Value = at; }
        // « 60 minutes » ne devient pas « 1 heure » pendant la saisie.
        else if (_unit.SelectedIndex is < 0 or > 2 || _every.Value * Units[_unit.SelectedIndex] != show.Minutes)
        {
            _unit.SelectedIndex = Array.FindLastIndex(Units, u => show.Minutes % u == 0);
            _every.Value = show.Minutes / Units[_unit.SelectedIndex];
        }
        _every.Visible = _unit.SelectedIndex < 3;
        _at.Visible = !_every.Visible;
    }

    // ── Profils et déclencheurs ──

    private void NewProfile()
    {
        if (TextPrompt.Ask(FindForm(), L.T("Nouveau profil"), L.T("Nom du profil :"), WallpaperLogic.FreeName(Cfg, L.T("Profil"))) is { } name)
            Cmd.AddWallpaperProfile(new() { Surfaces = { new() { Source = WallpaperSource.Folder } } }, name);
    }

    private void RenameProfile()
    {
        if (TextPrompt.Ask(FindForm(), L.T("Renommer le profil"), L.T("Nouveau nom :"), Active.Name) is not { } name || name == Active.Name) return;
        if (!Cmd.RenameWallpaperProfile(Active, name)) ShowMessage(_keyMsg, L.F("Un autre profil s'appelle déjà « {0} ».", name), true);
    }

    private void DeleteProfile()
    {
        if (Confirm(FindForm()!, L.F("Supprimer le profil « {0} » et ses déclencheurs ?", Active.Name))) Cmd.DeleteWallpaperProfile(Active);
    }

    private void Export()
    {
        var name = string.Join("_", Active.Name.Split(Path.GetInvalidFileNameChars()));
        using var dialog = new SaveFileDialog { Filter = "JSON|*.json", FileName = name + ".json" };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(dialog.FileName, WallpaperLogic.Export(Active));
            ShowMessage(_keyMsg, L.T("Profil exporté, sans les images : seul leur emplacement est noté."), false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowMessage(_keyMsg, ex.Message, true); }
    }

    private void Import()
    {
        using var dialog = new OpenFileDialog { Filter = "JSON|*.json", CheckFileExists = true };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            var profile = new FileInfo(dialog.FileName).Length < 4_000_000 ? WallpaperLogic.Import(File.ReadAllText(dialog.FileName)) : null;
            if (profile is null) { ShowMessage(_keyMsg, L.T("Ce fichier n'est pas un profil de fond d'écran."), true); return; }
            Cmd.AddWallpaperProfile(profile, profile.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowMessage(_keyMsg, ex.Message, true); }
    }

    private string Displays => MonitorIds.SetKey(Ctx.Engine.MonitorStates.Select(m => m.Id));

    private void AddTrigger()
    {
        var (when, value) = _when.SelectedIndex switch
        {
            0 => (WallpaperWhen.Displays, Displays),
            1 => (WallpaperWhen.Theme, "Light"),
            2 => (WallpaperWhen.Theme, "Dark"),
            3 => (WallpaperWhen.Time, $"{_from.Text}-{_to.Text}"),
            _ => (WallpaperWhen.Workspace, _workspace.SelectedItem as string ?? ""),
        };
        var trigger = new WallpaperTrigger { When = when, Value = value, Profile = _target.SelectedItem as string ?? "" };
        if (WallpaperShow.IsValid(trigger)) Cmd.EditWallpaperTriggers(l => l.Add(trigger));
    }

    private string Describe(WallpaperTrigger t) => L.F("{0} : profil « {1} »", t.When switch
    {
        WallpaperWhen.Displays => t.Value == Displays ? L.T("Écrans branchés en ce moment") : L.F("Autres écrans ({0})", t.Value.Split('|').Length),
        WallpaperWhen.Theme => t.Value == "Dark" ? L.T("Thème sombre de Windows") : L.T("Thème clair de Windows"),
        WallpaperWhen.Time => t.Value,
        _ => L.F("Espace « {0} »", t.Value),
    }, t.Profile);

    // ── Page ──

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

    public override bool Reveal(string text)
    {
        if (!Cfg.Enabled) return base.Reveal(L.T("Gérer les fonds d'écran"));
        if (!_showAdvanced) { _showAdvanced = true; Reload(); }
        return base.Reveal(text) || base.Reveal(L.T("Contenu")); // réglage absent pour ce contenu
    }

    protected override void OnReload()
    {
        var service = Ctx.Wallpaper;
        var profile = Cfg.Enabled ? Cfg.Active() : null;
        bool locked = service.Locked;
        if (!_asking) _enabled.Checked = Cfg.Enabled;
        _enabled.Enabled = !locked;
        _takeBack.Visible = Cfg.Enabled && service.Released && !locked;

        if (locked) _msg.Show(L.T("L'administrateur de ce PC interdit de changer le fond d'écran."), InfoBar.Kind.Warning);
        else if (_takeBack.Visible) _msg.Show(L.T("Le fond d'écran a été changé hors de SplitScreen, qui n'y touche plus."), InfoBar.Kind.Warning);
        else if (Cfg.Enabled && service.Problems.Count > 0) _msg.Show(string.Join("\n", service.Problems.Values.Distinct()), InfoBar.Kind.Error);
        else _msg.Text = "";

        bool usable = profile is not null && !locked;
        _screensCard.Visible = _imageCard.Visible = _advanced.Visible = _profileRow.Visible = usable;
        if (!usable) _showCard.Visible = false;
        if (!usable) foreach (var c in _advancedCards) c.Visible = false;
        if (profile is null || locked) return;

        // Les écrans d'une image étendue se choisissent ensemble.
        _map.SetData(Ctx.Engine.MonitorStates, id => WallpaperLogic.SurfaceOf(profile, id) is { Monitors.Count: > 1, PerZone: false } s ? s.Monitors : [id]);
        var chosen = _map.Chosen;
        var surface = Surface;
        _extended = chosen.Count > 1 && !surface.PerZone && surface.Monitors.Count > 1 && chosen.All(surface.Monitors.Contains);
        _extend.Checked = _extended;
        _extend.Enabled = chosen.Count > 1;
        foreach (var sync in _sync) sync(surface);

        _pathHint.Visible = WallpaperLogic.HasImage(surface);
        _paths.Visible = _pathButtons.Visible = _pathHint.Visible && !WallpaperOnline.IsOnline(surface);
        _pathHint.Text = surface.Source == WallpaperSource.Web ? L.T("SplitScreen se connecte à ce site une fois par jour. JPEG, PNG ou WebP, 50 Mo au plus.")
            : surface.Source == WallpaperSource.Nasa ? L.T("SplitScreen se connecte aux sites science.nasa.gov et assets.science.nasa.gov une fois par jour. Un jour de vidéo, l'image la plus récente est gardée.")
            : IsFolder(surface) ? L.T("Sans dossier choisi, celui des images de Windows est utilisé.") : L.T("JPEG, PNG, BMP, GIF, TIFF, WebP ; HEIC et AVIF si Windows sait les ouvrir. Avec plusieurs images, elles défilent.");
        Fill(_paths, PathsOf(surface));
        PathButtons();

        var names = Cfg.Profiles.Select(p => p.Name).ToList();
        Fill(_profile, names, Cfg.Profiles.IndexOf(profile));
        Fill(_target, names);
        _deleteProfile.Enabled = names.Count > 1;
        Fill(_triggers, Cfg.Triggers.Select(Describe).ToList());
        Fill(_workspace, Ctx.Config.Snapshots.Select(s => s.Name).ToList());
        if (_when.SelectedIndex < 0) _when.SelectedIndex = 0;
        (_from.Parent!.Visible, _to.Parent!.Visible, _workspace.Parent!.Visible) = (_when.SelectedIndex == 3, _when.SelectedIndex == 3, _when.SelectedIndex == 4);

        var shown = service.Images().Where(i => i.Rotates && chosen.Contains(i.MonitorId)).Select(i => i.File).Distinct().ToList();
        _showCard.Visible = IsFolder(surface) || (surface.Source == WallpaperSource.Image && surface.Files.Count > 1);
        _shownFiles = shown;
        Fill(_shown, shown.Select(f => Path.GetFileName(f)).ToList());
        _shownRow.Visible = shown.Count > 0;
        _pause.Text = service.Paused ? L.T("Reprendre le diaporama") : L.T("Mettre le diaporama en pause");
        _unhide.Visible = Cfg.Excluded.Count > 0;
        _unhide.Text = L.F("Réafficher les images écartées ({0})", Cfg.Excluded.Count);
        _advanced.Text = _showAdvanced ? L.T("Masquer les réglages avancés") : L.T("Afficher les réglages avancés");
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
                if (!Cfg.Enabled || Cfg.Active() is not { } profile || IsDisposed) return;
                var plans = WallpaperLogic.Plan(profile, Ctx.Wallpaper.Screens(), Ctx.Wallpaper.FileOf); // copie des réglages : la page modifie l'original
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

    private Dictionary<string, Bitmap> Render(IReadOnlyList<WallpaperPlan> plans, IReadOnlyDictionary<string, Size> sizes)
    {
        DropSources(plans.SelectMany(p => p.Cells).Select(c => c.File).ToHashSet(StringComparer.OrdinalIgnoreCase));
        var images = new Dictionary<string, Bitmap>();
        foreach (var p in plans)
            if (sizes.TryGetValue(p.MonitorId, out var size))
                try { images[p.MonitorId] = WallpaperComposer.Draw(p, f => _sources.TryGetValue(f, out var known) ? known : _sources[f] = WallpaperComposer.Load(f, 1200), size.Width, size.Height); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { } // l'écran reste vide ; le service donne la raison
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

    /// <summary>Heure et minutes.</summary>
    private sealed class TimeBox : FlowLayoutPanel
    {
        private readonly NumericUpDown _hour = new() { Maximum = 23, Width = 56, AccessibleName = L.T("Heure") }, _minute = new() { Maximum = 59, Width = 56, AccessibleName = L.T("Minutes") };
        private bool _loading;

        public TimeBox(Action changed)
        {
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            WrapContents = false;
            RightToLeft = RightToLeft.No; // l'heure se lit toujours de gauche à droite
            Controls.AddRange([_hour, new Label { Text = ":", AutoSize = true, Margin = new Padding(0, 4, 0, 0) }, _minute]);
            foreach (var c in new[] { _hour, _minute }) c.ValueChanged += (_, _) => { if (!_loading) changed(); };
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public TimeOnly Value
        {
            get => new((int)_hour.Value, (int)_minute.Value);
            set { _loading = true; (_hour.Value, _minute.Value) = (value.Hour, value.Minute); _loading = false; }
        }

        [System.Diagnostics.CodeAnalysis.AllowNull] public override string Text { get => Value.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture); set { } }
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
            Show(_from, c.From);
            Show(_to, c.To);
            if (!_angle.Focused) _angle.Value = Math.Clamp(c.Angle, 0, 359);
            _to.Visible = _angle.Visible = gradient;
            _loading = false;
        }

        public static void Show(FluentButton button, string color)
        {
            if (button.Text != color) { button.Text = color; button.Swatch = Color.FromArgb(255, Color.FromArgb(WallpaperLogic.Rgb(color))); }
        }

        public static string? Pick(FluentButton button)
        {
            using var dialog = new ColorDialog { FullOpen = true, Color = button.Swatch ?? Color.Black };
            return dialog.ShowDialog(button.FindForm()) == DialogResult.OK ? $"#{dialog.Color.ToArgb() & 0xFFFFFF:X6}" : null;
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
