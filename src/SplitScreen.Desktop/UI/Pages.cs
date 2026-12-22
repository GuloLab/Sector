using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.Desktop.UI;

/// <summary>Page de la fenêtre principale : construite une fois, rechargée à chaque changement d'état.</summary>
internal abstract class Page : UserControl
{
    protected readonly DesktopHost Host;
    protected readonly AppCommands Cmd;
    /// <summary>Vrai pendant <see cref="Reload"/> : les événements des contrôles ne doivent rien modifier.</summary>
    protected bool Loading;

    protected Page(DesktopHost host)
    {
        Host = host;
        Cmd = host.Commands;
    }

    protected ZoneEngine Engine => Host.Engine;
    protected AppConfig Config => Host.Config;
    protected Window? Owner => TopLevel.GetTopLevel(this) as Window;

    /// <summary>Demande de navigation vers une autre page (clé).</summary>
    public event Action<string>? Navigate;
    protected void GoTo(string key) => Navigate?.Invoke(key);

    protected void Mount(params Control[] children)
    {
        var stack = Ui.Stack(12, children);
        stack.Margin = new(32, 8, 32, 20);
        Content = new ScrollViewer { Content = stack };
    }

    public void Reload()
    {
        bool was = Loading;
        Loading = true;
        try { OnReload(); }
        finally { Loading = was; }
    }

    protected abstract void OnReload();

    /// <summary>
    /// Résultat de recherche : affiche le premier contrôle dont le texte contient <paramref name="text"/> et donne le focus
    /// au premier contrôle utilisable à partir de lui.
    /// </summary>
    public void Reveal(string text)
    {
        var want = SettingsSearch.Fold(text);
        bool Matches(Control c) => new[] { (c as TextBlock)?.Text, (c as ContentControl)?.Content as string, AutomationProperties.GetName(c) }
            .Any(t => SettingsSearch.Fold(t).Contains(want));
        var from = this.GetLogicalDescendants().OfType<Control>().SkipWhile(c => !c.IsEffectivelyVisible || !Matches(c)).ToList();
        if (from.Count == 0) return;
        from[0].BringIntoView();
        from.FirstOrDefault(c => c.Focusable && c.IsEffectivelyEnabled && c.IsEffectivelyVisible)?.Focus(NavigationMethod.Tab);
    }

    /// <summary>Largeur réservée au texte d'une vignette.</summary>
    protected static TextBlock Caption(string text, double width) =>
        new() { Text = text, Width = width, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };

    /// <summary>Menu sous un bouton, rempli à l'ouverture avec les fenêtres d'application.</summary>
    protected void ShowWindowsMenu(Button anchor, Action<OpenWindow> pick)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var windows = Cmd.OpenWindows();
        if (windows.Count == 0) menu.Items.Add(new MenuItem { Header = L.T("(aucune fenêtre)"), IsEnabled = false });
        foreach (var w in windows) menu.Items.Add(Item(w.ToString(), () => pick(w)));
        menu.ShowAt(anchor);
    }

    protected static MenuItem Item(string text, Action click)
    {
        var i = new MenuItem { Header = new TextBlock { Text = text } }; // TextBlock : « _ » n'annonce pas une touche d'accès
        i.Click += (_, _) => click();
        return i;
    }
}

// ───────────────────────────── Accueil ─────────────────────────────

internal sealed class HomePage : Page
{
    private sealed record Tile(ZonesView Map, TextBlock Title, TextBlock Layout, Button Toggle, Button Show);

    private readonly TextBlock _status = Ui.Section(""), _hint = Ui.Hint(""), _counts = Ui.Hint("");
    private readonly Button _pause;
    private readonly WrapPanel _screens = new() { ItemSpacing = 24, LineSpacing = 12 };
    private readonly Dictionary<string, Tile> _tiles = new();
    private readonly StackPanel _keys = Ui.Stack(8), _spaces = Ui.Stack(8);
    private string? _spacesSignature; // null ≠ "" (liste vide) : le premier chargement construit toujours la carte

    public HomePage(DesktopHost host) : base(host)
    {
        _pause = Ui.Btn(L.T("Mettre en pause"), () => Cmd.SetPaused(!Engine.Paused));
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        var save = Ui.Btn(L.T("Enregistrer l'espace actuel…"), () => _ = Tray.SaveSnapshot(Host, Owner));
        var pair = new UniformGrid
        {
            Columns = 2, ColumnSpacing = 12, RowSpacing = 12,
            Children =
            {
                Ui.Card(Ui.Line(Ui.Section(L.T("Raccourcis essentiels")), Ui.Link(L.T("Tous ›"), () => GoTo("hotkeys"))), _keys,
                    Ui.Hint(L.F("Mod = {0}", HotkeyLabels.Display(DefaultHotkeys.Mod).Replace("+", " + ")))),
                Ui.Card(Ui.Line(Ui.Section(L.T("Espaces de travail")), Ui.Link(L.T("Gérer ›"), () => GoTo("workspaces"))), _spaces, save),
            },
        };
        pair.SizeChanged += (_, e) => pair.Columns = e.NewSize.Width < 700 ? 1 : 2;
        Mount(
            Ui.Line(Ui.Heading(L.T("Accueil")), _pause, Ui.Btn(L.T("Afficher les zones"), Cmd.ShowAllZones, primary: true)),
            Ui.Card(_status, _hint, _counts),
            Ui.Card(Ui.Line(Ui.Section(L.T("Écrans")), Ui.Link(L.T("Modifier les dispositions ›"), () => GoTo("screens"))), _screens),
            pair);
    }

    protected override void OnReload()
    {
        bool paused = Engine.Paused;
        var mons = Engine.MonitorStates.OrderBy(m => m.Info.Number).ToList();
        var active = mons.Where(m => !m.Layout.IsFull && !Engine.IsSuspended(m)).ToList();
        _status.Text = paused ? L.T("SplitScreen est en pause")
            : active.Count == 0 ? L.T("Aucun écran n'a de zones actives")
            : active.Count > 1 ? L.F("Les zones sont actives sur {0} écrans", active.Count)
            : L.F("Les zones sont actives sur {0} écran", active.Count);
        _hint.Text = paused ? L.T("Les fenêtres ne sont plus placées dans les zones. Reprenez pour les y replacer.")
            : L.F("Glissez une fenêtre en maintenant {0} pour la déposer dans une zone ({0}+Ctrl : sur plusieurs zones).", Config.DragModifier);
        _counts.Text = string.Join(" · ", $"{active.Sum(m => m.Zones.Count)} {L.T("zones")}", $"{Config.Rules.Count} {L.T("règles")}", $"{Config.Snapshots.Count} {L.T("espaces")}");
        _pause.Content = paused ? L.T("Reprendre") : L.T("Mettre en pause");

        if (!mons.Select(m => m.Id).ToHashSet().SetEquals(_tiles.Keys)) BuildTiles(mons);
        foreach (var m in mons)
        {
            var t = _tiles[m.Id];
            bool suspended = Engine.IsSuspended(m);
            t.Map.Set(m.Info.Bounds, suspended ? [] : m.Zones, true);
            t.Title.Text = m.Label;
            t.Layout.Text = suspended ? L.F("{0} — zones suspendues", m.Layout.Name) : m.Layout.Name;
            t.Toggle.Content = suspended ? L.T("Rétablir") : L.T("Suspendre");
            t.Toggle.IsEnabled = !m.Layout.IsFull;
            t.Toggle.Named(suspended ? L.F("Rétablir les zones de l'écran {0}", m.Info.Number) : L.F("Suspendre les zones de l'écran {0}", m.Info.Number));
            t.Show.Named(L.F("Montrer les zones de l'écran {0}", m.Info.Number));
        }

        _keys.Children.Clear();
        foreach (var a in HotkeyLabels.Essentials) _keys.Children.Add(Ui.Line(Ui.Text(HotkeyLabels.For(a)), Ui.KeyCaps(Cmd.KeyText(a))));

        string signature = string.Join("|", Config.Snapshots.Select(s => $"{s.Name}:{s.Entries.Count}:{s.Hotkey}"));
        if (signature == _spacesSignature) return;
        _spacesSignature = signature;
        _spaces.Children.Clear();
        if (Config.Snapshots.Count == 0) _spaces.Children.Add(Ui.Hint(L.T("Aucun espace : un espace mémorise la place de chaque fenêtre ouverte.")));
        foreach (var s in Config.Snapshots.Take(4))
        {
            string count = s.Entries.Count > 1 ? L.F("{0} fenêtres", s.Entries.Count) : L.F("{0} fenêtre", s.Entries.Count);
            if (!string.IsNullOrEmpty(s.Hotkey)) count += " · " + string.Join(" + ", HotkeyLabels.KeyCaps(s.Hotkey));
            _spaces.Children.Add(Ui.Line(Ui.Stack(0, Ui.Text(s.Name), Ui.Hint(count)),
                Ui.Btn(L.T("Restaurer"), () => Cmd.RestoreSnapshot(s), L.F("Restaurer l'espace {0}", s.Name))));
        }
    }

    private void BuildTiles(List<MonitorState> mons)
    {
        _screens.Children.Clear();
        _tiles.Clear();
        foreach (var id in mons.Select(m => m.Id))
        {
            var t = new Tile(new ZonesView { Width = 220, Height = 124 }, Ui.Bold(""), Ui.Hint(""),
                Ui.Btn("", () => { if (Cmd.Monitor(id) is { } m) Cmd.ToggleZones(m); }),
                Ui.Btn(L.T("Montrer"), () => { if (Cmd.Monitor(id) is { } m) Cmd.FlashMonitor(m); }));
            _tiles[id] = t;
            var tile = Ui.Stack(6, t.Map, t.Title, t.Layout, Ui.Row(t.Toggle, t.Show));
            tile.MaxWidth = 240;
            _screens.Children.Add(tile);
        }
    }
}

// ───────────────────────────── Écrans et dispositions ─────────────────────────────

internal sealed class ScreensPage : Page
{
    private sealed record Choice(LayoutDefinition Layout) { public override string ToString() => Layout.Name; }

    private const int ThumbWidth = 136;

    private readonly Canvas _map = new() { Height = 190, FlowDirection = FlowDirection.LeftToRight };
    private readonly TextBlock _chosen = Ui.Bold(""), _galleryTitle = Ui.Section("");
    private readonly WrapPanel _gallery = new() { ItemSpacing = 8, LineSpacing = 8 };
    private readonly NumericUpDown _gap = new() { Minimum = 0, Maximum = 100, FormatString = "0", Width = 130 };
    private readonly ComboBox _default = new() { Width = 260 };
    private readonly Button _rename, _delete;
    private readonly InfoBar _msg = new();
    private readonly DispatcherTimer _gapDebounce = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private string? _selected, _signature;

    public ScreensPage(DesktopHost host) : base(host)
    {
        _map.Named(L.T("Carte des écrans"));
        _map.SizeChanged += (_, _) => BuildMap();
        AutomationProperties.SetLiveSetting(_chosen, AutomationLiveSetting.Polite);
        _rename = Ui.Btn(L.T("Renommer…"), () => { if (Current is { } m) Rename(m.Layout); });
        _delete = Ui.Btn(L.T("Supprimer…"), () => { if (Current is { } m) Delete(m.Layout); });
        _gap.Named(L.T("Marge entre zones, en pixels"));
        _gap.ValueChanged += (_, _) =>
        {
            if (Loading) return;
            RefreshThumbs(); // aperçu immédiat dans les vignettes, application aux fenêtres après une courte pause
            _gapDebounce.Stop();
            _gapDebounce.Start();
        };
        _gapDebounce.Tick += (_, _) => { _gapDebounce.Stop(); Cmd.SetGap((int)(_gap.Value ?? 0)); };
        _default.Named(L.T("Disposition des nouveaux écrans"));
        _default.SelectionChanged += (_, _) => { if (!Loading && _default.SelectedItem is Choice c) Cmd.SetDefaultLayout(c.Layout.Id); };
        Mount(
            Ui.Heading(L.T("Écrans et dispositions")),
            Ui.Card(Ui.Section(L.T("1. Choisissez un écran")), Ui.Hint(L.T("Cliquez sur un écran de la carte, ou utilisez les flèches.")), _map, _chosen),
            Ui.Card(
                Ui.Line(_galleryTitle, Ui.Btn(L.T("Nouvelle disposition…"), () => { if (Current is { } m) Cmd.EditLayout(m, LayoutDefinition.FullId); }, primary: true)),
                Ui.Hint(L.T("Un clic applique la disposition tout de suite. Clic droit : plus d'actions. ★ = disposition des nouveaux écrans.")),
                _gallery,
                Ui.Row(Ui.Btn(L.T("Modifier la disposition actuelle…"), () => { if (Current is { } m) Cmd.EditLayout(m, m.Layout.Id); }),
                    Ui.Btn(L.T("Dupliquer"), () => { if (Current is { } m) Duplicate(m.Layout); }), _rename, _delete)),
            _msg,
            Ui.Card(Ui.Section(L.T("Réglages")),
                Ui.Setting(L.T("Marge entre zones"), L.T("En pixels à 100 % d'échelle ; l'aperçu des vignettes suit aussitôt."), _gap),
                Ui.Setting(L.T("Disposition des écrans jamais vus"), L.T("Appliquée la première fois qu'un écran est branché."), _default)));
    }

    private MonitorState? Current => Engine.MonitorStates.FirstOrDefault(m => m.Id == _selected) ?? Engine.Primary;

    protected override void OnReload()
    {
        BuildMap();
        var ms = Current;
        _chosen.Text = ms is null ? "" : Engine.IsSuspended(ms) ? L.F("Écran choisi : {0} · zones suspendues", ms.Label) : L.F("Écran choisi : {0}", ms.Label);
        _galleryTitle.Text = ms is null ? L.T("2. Choisissez une disposition") : L.F("2. Choisissez la disposition de l'écran {0}", ms.Info.Number);
        if (!_gap.IsKeyboardFocusWithin) _gap.Value = Config.Gap;

        var all = Config.AllLayouts();
        string signature = string.Join("|", all.Select(l => l.Id + ":" + l.Name + ":" + string.Join(",", l.Zones)));
        if (signature != _signature)
        {
            _signature = signature;
            _gallery.Children.Clear();
            foreach (var l in all) _gallery.Children.Add(Thumb(l));
            _default.ItemsSource = all.Select(l => new Choice(l)).ToList();
        }
        _default.SelectedItem = _default.Items.OfType<Choice>().FirstOrDefault(c => c.Layout.Id == Config.DefaultLayoutId);
        _rename.IsEnabled = _delete.IsEnabled = ms is not null && LayoutOps.IsCustom(Config, ms.Layout.Id);
        RefreshThumbs();
    }

    /// <summary>Un bouton par écran, à sa place et à l'échelle ; les flèches passent de l'un à l'autre.</summary>
    private void BuildMap()
    {
        var mons = Engine.MonitorStates;
        if (mons.Count == 0 || _map.Bounds.Width < 10) return;
        bool focused = _map.IsKeyboardFocusWithin;
        _map.Children.Clear();
        var t = PreviewTransform.Fit(mons.Select(m => m.Info.Bounds), (int)_map.Bounds.Width, (int)_map.Height, 4);
        foreach (var m in mons.OrderBy(m => m.Info.Number))
        {
            var r = t.Apply(m.Info.Bounds);
            var view = new ZonesView { Width = Math.Max(1, r.Width - 16), Height = Math.Max(1, r.Height - 36) };
            view.Set(m.Info.Bounds, Engine.IsSuspended(m) ? [] : m.Zones, true);
            bool current = m.Id == Current?.Id;
            var b = Ui.Btn("", () => { _selected = m.Id; Reload(); }, m.Label);
            b.Content = Ui.Stack(2, view, new TextBlock { Text = m.Label, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center });
            (b.Width, b.Height, b.Padding) = (Math.Max(24, r.Width - 4), Math.Max(24, r.Height), new(5));
            Frame(b, current);
            b.KeyDown += (_, e) =>
            {
                int d = e.Key is Key.Right or Key.Down ? 1 : e.Key is Key.Left or Key.Up ? -1 : 0;
                if (d == 0 || _map.Children.Count < 2) return;
                e.Handled = true;
                int i = (_map.Children.IndexOf(b) + d + _map.Children.Count) % _map.Children.Count;
                _selected = mons.OrderBy(x => x.Info.Number).ElementAt(i).Id;
                Reload();
            };
            Canvas.SetLeft(b, r.Left + 2);
            Canvas.SetTop(b, r.Top);
            _map.Children.Add(b);
            if (focused && current) b.Focus(NavigationMethod.Directional);
        }
    }

    private static void Frame(Button b, bool current)
    {
        b.BorderThickness = new(current ? 2 : 1);
        if (current) b.BorderBrush = Ui.Accent;
        else b.ClearValue(BorderBrushProperty);
    }

    private Button Thumb(LayoutDefinition l)
    {
        var b = Ui.Btn("", () => { if (Current is { } m) Cmd.SetLayout(m, l.Id); });
        b.Tag = l;
        b.Padding = new(8);
        b.VerticalAlignment = VerticalAlignment.Stretch;
        b.VerticalContentAlignment = VerticalAlignment.Top;
        b.Content = Ui.Stack(6, new ZonesView { Width = ThumbWidth }, Caption(l.Name, ThumbWidth));
        b.ContextMenu = new ContextMenu
        {
            Items =
            {
                Item(L.T("Appliquer"), () => { if (Current is { } m) Cmd.SetLayout(m, l.Id); }),
                Item(L.T("Modifier…"), () => { if (Current is { } m) Cmd.EditLayout(m, l.Id); }),
                Item(L.T("Dupliquer"), () => Duplicate(l)),
                Item(L.T("Renommer…"), () => Rename(l)),
                Item(L.T("Définir pour les nouveaux écrans"), () => Cmd.SetDefaultLayout(l.Id)),
                Item(L.T("Supprimer…"), () => Delete(l)),
            },
        };
        return b;
    }

    private void RefreshThumbs()
    {
        var ms = Current;
        var wa = ms?.Info.WorkArea ?? new RectI(0, 0, 1920, 1040);
        int gap = (int)(_gap.Value ?? 0);
        double scale = ThumbWidth / (double)Math.Max(1, wa.Width);
        int gapPx = ms is null ? gap : ZoneCalculator.ScaleGap(gap, ms.Info.Dpi);
        int thumbGap = gap == 0 ? 0 : Math.Max(1, (int)Math.Round(gapPx * scale * 3)); // exagéré ×3 pour rester visible
        var screen = new RectI(0, 0, ThumbWidth, Math.Clamp((int)(wa.Height * scale), 30, 140));
        foreach (var b in _gallery.Children.OfType<Button>())
        {
            var l = (LayoutDefinition)b.Tag!;
            var parts = ((StackPanel)b.Content!).Children;
            var view = (ZonesView)parts[0];
            view.Height = screen.Height;
            view.Set(screen, ZoneCalculator.ToPixels(l, screen, thumbGap), false);
            bool current = ms?.Layout.Id == l.Id, isDefault = l.Id == Config.DefaultLayoutId;
            ((TextBlock)parts[1]).Text = isDefault ? "★ " + l.Name : l.Name;
            Frame(b, current);
            b.Named((current, isDefault) switch
            {
                (true, true) => L.F("{0} (actuelle) (nouveaux écrans)", l.Name),
                (true, false) => L.F("{0} (actuelle)", l.Name),
                (false, true) => L.F("{0} (nouveaux écrans)", l.Name),
                _ => l.Name,
            });
        }
    }

    private void Duplicate(LayoutDefinition l) =>
        _msg.Show(L.F("« {0} » créée. Cliquez dessus pour l'appliquer, ou « Modifier… » pour la retoucher.", Cmd.DuplicateLayout(l.Id).Name));

    private async void Rename(LayoutDefinition l)
    {
        if (!LayoutOps.IsCustom(Config, l.Id)) { _msg.Show(L.T("Les modèles fournis ne se renomment pas : dupliquez-les d'abord."), true); return; }
        var name = await Ui.Ask(Owner, L.T("Renommer la disposition"), L.T("Nouveau nom :"), l.Name);
        if (name is not null && Cmd.RenameLayout(l.Id, name)) _msg.Show(L.F("Disposition renommée « {0} ».", name));
    }

    private async void Delete(LayoutDefinition l)
    {
        if (!LayoutOps.IsCustom(Config, l.Id)) { _msg.Show(L.T("Les modèles fournis ne peuvent pas être supprimés."), true); return; }
        if (!await Ui.Confirm(Owner, L.F("Supprimer la disposition « {0} » ?\nLes écrans qui l'utilisent reprendront la disposition par défaut.", l.Name))) return;
        Cmd.DeleteLayout(l.Id);
        _msg.Show(L.F("« {0} » supprimée.", l.Name));
    }
}

// ───────────────────────────── Raccourcis ─────────────────────────────

internal sealed class HotkeysPage : Page
{
    private static readonly string[] DragKeys = ["Shift", "Ctrl", "Alt"];

    private readonly TextBox _filter = new() { Width = 260 };
    private readonly Table _list;
    private readonly HotkeyBox _box = new();
    private readonly InfoBar _msg = new();
    private readonly ComboBox _drag = new() { ItemsSource = DragKeys, Width = 120 };

    public HotkeysPage(DesktopHost host) : base(host)
    {
        _filter.PlaceholderText = L.T("Filtrer par action ou touche");
        _filter.Named(L.T("Filtrer par action ou touche"));
        _filter.OnText(Reload);
        _drag.Named(L.T("Touche du glisser"));
        _drag.SelectionChanged += (_, _) => { if (!Loading && _drag.SelectedItem is string k) Cmd.SetDragModifier(k); };
        _list = new Table(L.T("Raccourcis"), 340, (L.T("Action"), 400), (L.T("Combinaison"), 190), (L.T("État"), 200));
        _list.SelectionChanged += () => { ShowSelected(); _msg.Show(""); };
        SizeChanged += (_, e) => _list.ListHeight = Math.Max(240, e.NewSize.Height - 470); // la liste prend la hauteur restante
        _box.Named(L.T("Nouvelle combinaison"));
        _box.CaptureStarted += Cmd.SuspendHotkeys;
        _box.CaptureEnded += Cmd.ResumeHotkeys;
        _box.Captured += OnCaptured;
        _box.Rejected += e => _msg.Show(e, true);
        Mount(
            Ui.Line(Ui.Heading(L.T("Raccourcis")), _filter, Ui.Btn(L.T("Tout réinitialiser…"), ResetAll)),
            Ui.Card(
                Ui.Setting(L.T("Mod : touches communes aux raccourcis"), L.T("Chaque raccourci de SplitScreen commence par ces touches."), Ui.KeyCaps(DefaultHotkeys.Mod)),
                Ui.Setting(L.T("Touche à maintenir pendant un glisser"), L.T("Pour déposer une fenêtre dans une zone avec la souris."), _drag)),
            _msg,
            Ui.Card(
                Ui.Hint(L.T("Sélectionnez une action, cliquez dans « Nouvelle combinaison » puis appuyez sur les touches. Elle s'applique aussitôt si elle est libre ; Échap annule.")),
                _list,
                Ui.Row(Ui.Text(L.T("Nouvelle combinaison :")), _box,
                    Ui.Btn(L.T("Désactiver"), () => { if (Selected is { } a) Apply(a, ""); }),
                    Ui.Btn(L.T("Réinitialiser"), () => { if (Selected is { } a) { Cmd.ResetHotkey(a); _msg.Show(L.T("Raccourci par défaut rétabli.")); } }))));
    }

    private HotkeyAction? Selected => _list.Selected as HotkeyAction?;

    protected override void OnReload()
    {
        var q = SettingsSearch.Fold(_filter.Text);
        var lines = new List<Table.Line>();
        foreach (var group in HotkeyLabels.Groups)
        {
            var shown = Enum.GetValues<HotkeyAction>().Where(a => HotkeyLabels.GroupOf(a) == group).Select(Line)
                .Where(l => q.Length == 0 || l.Cells.Take(2).Any(c => SettingsSearch.Fold(c).Contains(q))).ToList();
            if (shown.Count > 0) lines.Add(new(null, false, group));
            lines.AddRange(shown);
        }
        _list.Fill(lines, selectFirst: true);
        ShowSelected();
        _drag.SelectedItem = DragKeys.FirstOrDefault(k => k.Equals(Config.DragModifier, StringComparison.OrdinalIgnoreCase)) ?? "Shift";
    }

    private Table.Line Line(HotkeyAction a)
    {
        var configured = Config.Hotkeys.GetValueOrDefault(a) ?? "";
        bool active = Cmd.EffectiveHotkeys.TryGetValue(a, out var effective);
        bool problem = Cmd.HotkeyProblems.TryGetValue(a, out var p) && configured.Length > 0;
        string state = configured.Length == 0 ? L.T("désactivé") : problem ? p! : active ? L.T("actif") : L.T("inactif");
        return new(a, configured.Length > 0 && (problem || !active), HotkeyLabels.For(a), string.Join(" + ", HotkeyLabels.KeyCaps(active ? effective : configured)), state);
    }

    private void ShowSelected() { if (Selected is { } a) _box.Value = Config.Hotkeys.GetValueOrDefault(a) ?? ""; }

    private async void ResetAll()
    {
        if (!await Ui.Confirm(Owner, L.T("Rétablir tous les raccourcis par défaut ?"))) return;
        Cmd.ResetAllHotkeys();
        _msg.Show(L.T("Tous les raccourcis par défaut sont rétablis."));
    }

    private void OnCaptured(Hotkey? hk)
    {
        if (Selected is not { } a) return;
        var conflicts = hk is null ? [] : Cmd.HotkeyConflictsFor(hk.Value, a, null);
        if (conflicts.Count > 0) _msg.Show(L.F("{0} Choisissez une autre combinaison.", string.Join(" ", conflicts)), true);
        else Apply(a, hk?.ToString() ?? "");
    }

    private void Apply(HotkeyAction a, string text)
    {
        _list.FocusList(); // fin de capture : les raccourcis sont réenregistrés
        Cmd.SetHotkey(a, text);
        if (text.Length == 0) _msg.Show(L.F("« {0} » : raccourci désactivé.", HotkeyLabels.For(a)));
        else if (Cmd.HotkeyProblems.TryGetValue(a, out var problem)) _msg.Show(L.F("« {0} » : {1}.", HotkeyLabels.Display(text), problem), true);
        else _msg.Show(L.F("« {0} » : {1} enregistré.", HotkeyLabels.For(a), HotkeyLabels.Display(text)));
    }
}

// ───────────────────────────── Options ─────────────────────────────

internal sealed class OptionsPage : Page
{
    private const string SupportAddress = "splitscreen@gulolab.fr";

    private readonly (string Code, string Name)[] _languages = MainPages.Languages();
    private readonly List<(MaximizeMode Mode, RadioButton Radio)> _modes = [];
    private readonly ToggleSwitch _resnap, _autostart, _minimized;
    private readonly ComboBox _language = new() { Width = 260 };
    private readonly TextBlock _help = Ui.Text("");
    private readonly InfoBar _msg = new();

    public OptionsPage(DesktopHost host) : base(host)
    {
        foreach (var (mode, text) in Cmd.MaximizeModes)
        {
            var r = new RadioButton { Content = text, GroupName = "maximize" };
            r.IsCheckedChanged += (_, _) => { if (!Loading && r.IsChecked == true) Cmd.SetMaximizeMode(mode); };
            _modes.Add((mode, r));
        }
        _resnap = Ui.Switch(L.T("Replacer les fenêtres dans leurs zones après un changement d'écrans"), v => { if (!Loading) Cmd.SetResnapOnDisplayChange(v); });
        _autostart = Ui.Switch(L.T("Démarrer SplitScreen à l'ouverture de session"), v => { if (!Loading) Cmd.SetAutoStart(v); });
        _minimized = Ui.Switch(L.T("Démarrer réduit dans la zone de notification"), v => { if (!Loading) Cmd.SetStartMinimized(v); });
        var restart = Ui.Btn(L.T("Redémarrer SplitScreen"), Cmd.Restart);
        restart.IsVisible = false;
        _language.ItemsSource = _languages.Select(l => l.Name).ToList();
        _language.Named(L.T("Langue de l'interface"));
        _language.SelectionChanged += (_, _) =>
        {
            if (Loading || _language.SelectedIndex < 0) return;
            Cmd.SetLanguage(_languages[_language.SelectedIndex].Code);
            restart.IsVisible = true;
        };
        var support = Ui.Link(SupportAddress, WriteToSupport);
        Mount(
            Ui.Heading(L.T("Options")),
            Ui.Card([Ui.Section(L.T("Bouton Agrandir des fenêtres")), .. _modes.Select(m => m.Radio)]),
            Ui.Card(Ui.Section(L.T("Comportement")),
                Ui.Setting(L.T("Replacer les fenêtres après un changement d'écrans"), L.T("Branchement, débranchement ou changement de résolution."), _resnap)),
            Ui.Card(Ui.Section(L.T("Langue")),
                Ui.Setting(L.T("Langue de l'interface"), L.T("Appliquée au prochain lancement de SplitScreen."), _language), restart),
            Ui.Card(Ui.Section(L.T("Démarrage")), Ui.Setting(L.T("Démarrer SplitScreen à l'ouverture de session"), null, _autostart),
                Ui.Setting(L.T("Démarrer réduit dans la zone de notification"), L.T("Au démarrage de l'ordinateur, SplitScreen n'ouvre pas sa fenêtre : double-cliquez sur son icône pour l'afficher."), _minimized)),
            Ui.Card(Ui.Section(L.T("Configuration")), Ui.Hint(host.ConfigPath),
                Ui.Row(Ui.Btn(L.T("Ouvrir config.json"), Cmd.OpenConfigFile), Ui.Btn(L.T("Recharger la configuration"), Cmd.ReloadConfig), Ui.Btn(L.T("Ouvrir les journaux"), Cmd.OpenLogs))),
            Ui.Card(Ui.Section(L.T("Aide — raccourcis")), _help),
            Ui.Card(Ui.Section(L.T("À propos")), Ui.Text(L.F("SplitScreen {0} — gestionnaire d'écrans virtuels", App.Version)),
                Ui.Row(Ui.Text(L.T("Assistance :")), support), _msg, Ui.Row(Ui.Btn(L.T("Quitter SplitScreen"), Quit))));
    }

    protected override void OnReload()
    {
        foreach (var (mode, radio) in _modes) radio.IsChecked = Cmd.IsMaximizeMode(mode);
        _resnap.IsChecked = Config.ResnapOnDisplayChange;
        _language.SelectedIndex = Math.Max(0, Array.FindIndex(_languages, l => l.Code == Config.Language?.Trim().ToLowerInvariant()));
        _autostart.IsChecked = Cmd.AutoStartEnabled;
        _minimized.IsChecked = Config.StartMinimized;
        _help.Text = Cmd.HelpText().Replace("\t", "  —  ").TrimEnd();
    }

    private async void WriteToSupport()
    {
        if (Host.OpenMail(SupportAddress)) return;
        if (Owner?.Clipboard is { } clipboard) await clipboard.SetTextAsync(SupportAddress);
        _msg.Show(L.F("Adresse copiée : {0}", SupportAddress));
    }

    private async void Quit()
    {
        if (await Ui.Confirm(Owner, L.T("Quitter SplitScreen ? Les fenêtres agrandies retrouveront tout l'écran."))) Cmd.Exit();
    }
}

// ───────────────────────────── Règles par application ─────────────────────────────

internal sealed class RulesPage : Page
{
    private readonly Table _list;
    private readonly TextBox _process, _class, _title, _ignoredText = new() { Width = 200, PlaceholderText = "obs" };
    private readonly RadioButton _zone = new() { GroupName = "action" }, _ignore = new() { GroupName = "action" };
    private readonly ComboBox _monitor = new() { Width = 320 };
    private readonly WrapPanel _zones = new() { ItemSpacing = 12 };
    private readonly CheckBox _maximize = new();
    private readonly InfoBar _msg = new();
    private readonly TextBlock _test = Ui.Hint("");
    private readonly ListBox _ignored = new() { Height = 110 };
    private readonly StackPanel _editor;
    /// <summary>Copie en cours d'édition ; recopiée dans la configuration dès qu'elle est valide.</summary>
    private WindowRule? _draft;
    /// <summary>Règle de la configuration que le brouillon remplace ; null pour une nouvelle règle.</summary>
    private WindowRule? _edited;

    public RulesPage(DesktopHost host) : base(host)
    {
        _list = new Table(L.T("Règles"), 170, (L.T("Application"), 170), (L.T("Classe"), 150), (L.T("Titre contient"), 140), (L.T("Action"), 260));
        _list.SelectionChanged += () => { if (!Loading) Edit(_list.Selected as int? ?? -1); };
        _test.IsVisible = false;
        AutomationProperties.SetLiveSetting(_test, AutomationLiveSetting.Polite);

        _process = Field(L.F("Exécutable, par exemple {0}", RuleLogic.ExampleProcess()));
        _class = Field(L.T("Classe de fenêtre, facultatif"));
        _title = Field(L.T("Le titre contient, facultatif"));
        _zone.Content = L.T("Placer dans une zone");
        _ignore.Content = L.T("Ne jamais gérer cette application");
        _maximize.Content = L.T("Agrandie dans la zone");
        foreach (ToggleButton b in new ToggleButton[] { _zone, _ignore, _maximize }) b.IsCheckedChanged += (_, _) => DraftChanged();
        _monitor.Named(L.T("Écran"));
        _monitor.SelectionChanged += (_, _) => { if (!Loading) { BuildZoneBoxes(); DraftChanged(); } };
        _editor = Ui.Stack(10, Row(L.T("Exécutable"), _process), Row(L.T("Classe de fenêtre (facultatif)"), _class), Row(L.T("Titre contient (facultatif)"), _title),
            Row(L.T("Action"), Ui.Row(_zone, _ignore)), Row(L.T("Écran"), _monitor), Row(L.T("Zones (plusieurs = étirée)"), _zones), Row("", _maximize));

        var add = Ui.Btn(L.T("Ajouter depuis une fenêtre ouverte ▾"), () => { }, primary: true);
        add.Click += (_, _) => ShowWindowsMenu(add, w =>
        {
            var rule = Cmd.RuleFromWindow(w.Handle, ignore: false);
            Cmd.AddRule(rule);
            Edit(Config.Rules.Count - 1);
            _msg.Show(L.F("Règle ajoutée pour {0} (zone actuelle de la fenêtre). Ajustez-la ci-dessous.", rule.Process));
        });
        _ignored.Named(L.T("Applications ignorées"));
        _ignoredText.Named(L.T("Exécutable à ignorer"));
        var ignoreFrom = Ui.Btn(L.T("Depuis une fenêtre ▾"), () => { });
        ignoreFrom.Click += (_, _) => ShowWindowsMenu(ignoreFrom, w => AddIgnored(w.Process));
        Mount(
            Ui.Heading(L.T("Règles par application")),
            Ui.Card(Ui.Section(L.T("Règles")),
                Ui.Hint(L.T("Une règle place automatiquement les nouvelles fenêtres d'une application dans une zone, ou demande de ne jamais la gérer.")),
                _list,
                Ui.Row(add, Ui.Btn(L.T("Ajouter à la main"), NewDraft), Ui.Btn(L.T("Tester : fenêtres correspondantes"), TestDraft), Ui.Btn(L.T("Supprimer la règle…"), DeleteSelected)),
                _test),
            _msg,
            Ui.Card(Ui.Section(L.T("Règle sélectionnée")), Ui.Hint(L.T("Les modifications sont enregistrées dès que la règle est complète.")), _editor),
            Ui.Card(Ui.Section(L.T("Applications ignorées")),
                Ui.Hint(L.T("SplitScreen ne touche jamais aux fenêtres de ces exécutables (en plus des règles « ne jamais gérer »).")),
                _ignored,
                Ui.Row(_ignoredText, Ui.Btn(L.T("Ajouter"), () => AddIgnored(_ignoredText.Text ?? "")), ignoreFrom,
                    Ui.Btn(L.T("Retirer"), () => { if (_ignored.SelectedItem is string p) Cmd.RemoveIgnoredProcess(p); }))));
    }

    private TextBox Field(string accessible)
    {
        var t = new TextBox { Width = 320 }.Named(accessible);
        t.OnText(DraftChanged);
        return t;
    }

    private static Grid Row(string label, Control c)
    {
        c.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(c, 1);
        return new Grid { ColumnDefinitions = new("230,*"), Children = { Ui.Text(label), c } };
    }

    protected override void OnReload()
    {
        var rules = Config.Rules;
        if (_edited is not null && !rules.Contains(_edited)) _edited = _draft = null; // supprimée ailleurs
        _list.Fill(rules.Select((r, i) => new Table.Line(i, false, r.Process, r.ClassName ?? "", r.TitleContains ?? "", RuleLogic.ActionText(r))), selectFirst: false);
        _list.Selected = _edited is null ? null : rules.IndexOf(_edited);

        int count = Math.Max(Engine.MonitorStates.Count, _draft?.Monitor ?? 1);
        _monitor.ItemsSource = Enumerable.Range(1, count).Select(n => MonitorByNumber(n)?.Label ?? L.F("Écran {0} (absent)", n)).ToList();
        if (_draft is not null && (_process.IsFocused || _class.IsFocused || _title.IsFocused)) _monitor.SelectedIndex = (_draft?.Monitor ?? 1) - 1; // ne pas remplacer le texte en cours de frappe
        else LoadDraft();

        var keep = _ignored.SelectedItem;
        _ignored.ItemsSource = Config.IgnoredProcesses.ToList();
        _ignored.SelectedItem = keep;
    }

    private MonitorState? MonitorByNumber(int n) => Engine.MonitorStates.FirstOrDefault(m => m.Info.Number == n);

    private void Edit(int index)
    {
        _edited = Config.Rules.ElementAtOrDefault(index);
        _draft = _edited is null ? null : RuleLogic.Clone(_edited);
        _msg.Show("");
        ShowTest("");
        Reload();
    }

    private void NewDraft()
    {
        Edit(-1);
        _draft = new WindowRule { Process = "", Monitor = 1, Zones = [1] };
        Reload();
        _process.Focus();
        _msg.Show(L.T("Nouvelle règle : indiquez l'exécutable ; elle est enregistrée dès qu'elle est complète."));
    }

    /// <summary>Appelé pendant un rechargement : les champs remplis ici ne modifient pas la règle.</summary>
    private void LoadDraft()
    {
        _editor.IsEnabled = _draft is not null;
        var d = _draft ?? new WindowRule { Process = "" };
        _process.Text = d.Process;
        _class.Text = d.ClassName ?? "";
        _title.Text = d.TitleContains ?? "";
        _zone.IsChecked = d.Action == RuleAction.Zone;
        _ignore.IsChecked = d.Action == RuleAction.Ignore;
        _monitor.SelectedIndex = Math.Clamp(d.Monitor - 1, 0, _monitor.ItemCount - 1);
        _maximize.IsChecked = d.Maximize;
        BuildZoneBoxes();
        UpdateEnabled();
    }

    private void BuildZoneBoxes()
    {
        var selected = _draft?.Zones ?? [];
        int count = MonitorByNumber(_monitor.SelectedIndex + 1) is { } m && !m.Layout.IsFull ? m.Layout.Zones.Count : 4;
        count = Math.Clamp(Math.Max(count, selected.DefaultIfEmpty(1).Max()), 1, 9);
        _zones.Children.Clear();
        for (int z = 1; z <= count; z++)
        {
            var box = new CheckBox { Content = z.ToString(), Tag = z, IsChecked = selected.Contains(z) }.Named(L.F("Zone {0}", z));
            box.IsCheckedChanged += (_, _) => DraftChanged();
            _zones.Children.Add(box);
        }
    }

    private void UpdateEnabled() => _monitor.IsEnabled = _zones.IsEnabled = _maximize.IsEnabled = _zone.IsChecked == true;

    private void DraftChanged()
    {
        if (Loading || _draft is null) return;
        UpdateEnabled();
        static string? Optional(TextBox t) => string.IsNullOrWhiteSpace(t.Text) ? null : t.Text.Trim();
        _draft.Process = RuleLogic.NormalizeProcess(_process.Text ?? "");
        _draft.ClassName = Optional(_class);
        _draft.TitleContains = Optional(_title);
        _draft.Action = _ignore.IsChecked == true ? RuleAction.Ignore : RuleAction.Zone;
        _draft.Monitor = Math.Max(1, _monitor.SelectedIndex + 1);
        _draft.Zones = _zones.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (int)c.Tag!).ToList();
        _draft.Maximize = _maximize.IsChecked == true;
        var errors = RuleLogic.Validate(_draft);
        if (errors.Count > 0) { _msg.Show(L.F("{0} (non enregistrée)", string.Join(" ", errors)), true); return; }
        if (RuleLogic.Store(Config, _edited, _draft) is not { } stored) { Edit(-1); return; } // supprimée entre-temps
        _edited = stored;
        Cmd.UpdateRule(stored);
        _msg.Show(L.F("Règle enregistrée : {0}.", RuleLogic.Describe(_draft)));
    }

    private async void DeleteSelected()
    {
        if (_edited is not { } r) return;
        if (!await Ui.Confirm(Owner, L.F("Supprimer la règle « {0} » ?", RuleLogic.Describe(r)))) return;
        _edited = _draft = null;
        Cmd.DeleteRule(r);
        _msg.Show(L.T("Règle supprimée."));
    }

    private void ShowTest(string text) { _test.Text = text; _test.IsVisible = text.Length > 0; }

    private void TestDraft()
    {
        if (_draft is null || string.IsNullOrWhiteSpace(_draft.Process)) { ShowTest(L.T("Sélectionnez ou créez d'abord une règle.")); return; }
        var matches = Cmd.MatchingWindows(_draft);
        ShowTest(matches.Count == 0
            ? L.T("Aucune fenêtre ouverte ne correspond à cette règle.")
            : L.F("{0} fenêtre(s) correspondent : {1}", matches.Count, string.Join(" · ", matches.Take(6).Select(m => m.Title.Length > 50 ? m.Title[..50] + "…" : m.Title))));
    }

    private void AddIgnored(string text)
    {
        if (!Cmd.AddIgnoredProcess(text)) { _msg.Show(L.F("Nom d'exécutable invalide (ex. {0}, sans chemin).", "obs"), true); return; }
        _ignoredText.Text = "";
        _msg.Show(L.F("{0} ajouté aux applications ignorées.", RuleLogic.NormalizeProcess(text)));
    }
}

// ───────────────────────────── Espaces de travail ─────────────────────────────

internal sealed class WorkspacesPage : Page
{
    private readonly Table _list, _detail;
    private readonly HotkeyBox _hotkey = new();
    private readonly InfoBar _msg = new();
    private readonly WrapPanel _actions, _keyRow;

    public WorkspacesPage(DesktopHost host) : base(host)
    {
        _list = new Table(L.T("Espaces de travail"), 180, (L.T("Nom"), 240), (L.T("Fenêtres"), 90), (L.T("Raccourci"), 190), (L.T("État"), 200));
        _list.SelectionChanged += () => { ShowDetail(); _msg.Show(""); };
        _list.Activated += Restore;
        _detail = new Table(L.T("Fenêtres mémorisées"), 160, (L.T("Application"), 150), (L.T("Titre"), 320), (L.T("Écran"), 90), (L.T("Emplacement"), 200));
        _hotkey.Named(L.T("Raccourci de l'espace"));
        _hotkey.CaptureStarted += Cmd.SuspendHotkeys;
        _hotkey.CaptureEnded += Cmd.ResumeHotkeys;
        _hotkey.Captured += OnCaptured;
        _hotkey.Rejected += e => _msg.Show(e, true);
        _actions = Ui.Row(Ui.Btn(L.T("Restaurer"), Restore), Ui.Btn(L.T("Remplacer par l'espace actuel"), Replace), Ui.Btn(L.T("Renommer…"), Rename), Ui.Btn(L.T("Supprimer…"), Delete));
        _keyRow = Ui.Row(Ui.Text(L.T("Raccourci :")), _hotkey, Ui.Btn(L.T("Effacer"), () => OnCaptured(null)));
        Mount(
            Ui.Line(Ui.Heading(L.T("Espaces de travail")), Ui.Btn(L.T("Enregistrer l'espace actuel…"), SaveCurrent, primary: true)),
            Ui.Card(Ui.Section(L.T("Espaces")),
                Ui.Hint(L.T("Un espace mémorise la place de chaque fenêtre ouverte. Restaurez-le d'un double-clic, d'un bouton ou par son raccourci.")),
                _list, _actions, _keyRow),
            _msg,
            Ui.Card(Ui.Section(L.T("Fenêtres mémorisées")), _detail));
    }

    private Snapshot? Selected => _list.Selected as Snapshot;

    protected override void OnReload()
    {
        _list.Fill(Config.Snapshots.Select(s =>
        {
            bool problem = Cmd.SnapshotHotkeyProblems.TryGetValue(s.Name, out var p);
            string state = string.IsNullOrEmpty(s.Hotkey) ? "" : problem ? p! : L.T("actif");
            return new Table.Line(s, problem && state.Length > 0, s.Name, s.Entries.Count.ToString(), string.Join(" + ", HotkeyLabels.KeyCaps(s.Hotkey)), state);
        }), selectFirst: true);
        ShowDetail();
    }

    private void ShowDetail()
    {
        var s = Selected;
        _actions.IsEnabled = _keyRow.IsEnabled = s is not null;
        _hotkey.Value = s?.Hotkey ?? "";
        _detail.Fill((s?.Entries ?? []).Select(e => new Table.Line(e, false, e.Process, e.Title,
            Engine.MonitorStates.FirstOrDefault(m => m.Id == e.MonitorId) is { } m ? L.F("Écran {0}", m.Info.Number) : L.T("absent"), SnapshotOps.Placement(e))), selectFirst: false);
    }

    private async void SaveCurrent()
    {
        if (await Tray.SaveSnapshot(Host, Owner) is not { } snap) return;
        Reload();
        _list.Selected = snap;
        _msg.Show(L.F("Espace « {0} » enregistré ({1} fenêtres). Ajoutez-lui un raccourci si besoin.", snap.Name, snap.Entries.Count));
    }

    private void Restore()
    {
        if (Selected is { } s) _msg.Show(L.F("Espace « {0} » restauré : {1} fenêtre(s) replacée(s).", s.Name, Cmd.RestoreSnapshot(s)));
    }

    private async void Replace()
    {
        if (Selected is not { } s || !await Ui.Confirm(Owner, L.F("Remplacer « {0} » par la disposition actuelle des fenêtres ?", s.Name))) return;
        Cmd.ReplaceSnapshot(s);
        _msg.Show(L.F("Espace « {0} » mis à jour ({1} fenêtres).", s.Name, s.Entries.Count));
    }

    private async void Rename()
    {
        if (Selected is not { } s || await Ui.Ask(Owner, L.T("Renommer l'espace"), L.T("Nouveau nom :"), s.Name) is not { } name) return;
        if (!Cmd.RenameSnapshot(s, name)) _msg.Show(L.F("Un autre espace s'appelle déjà « {0} ».", name), true);
    }

    private async void Delete()
    {
        if (Selected is not { } s || !await Ui.Confirm(Owner, L.F("Supprimer l'espace de travail « {0} » ?", s.Name))) return;
        Cmd.DeleteSnapshot(s);
        _msg.Show(L.F("Espace « {0} » supprimé.", s.Name));
    }

    private void OnCaptured(Hotkey? hk)
    {
        if (Selected is not { } s) return;
        var conflicts = hk is null ? [] : Cmd.HotkeyConflictsFor(hk.Value, null, s);
        if (conflicts.Count > 0) { _msg.Show(L.F("{0} Choisissez une autre combinaison.", string.Join(" ", conflicts)), true); return; }
        _list.FocusList(); // fin de capture : les raccourcis sont réenregistrés
        Cmd.SetSnapshotHotkey(s, hk?.ToString());
        _msg.Show(hk is null ? L.T("Raccourci effacé.") : L.F("Raccourci {0} enregistré pour « {1} ».", hk.Value.Label(), s.Name));
    }
}
