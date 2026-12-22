using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Sector.Core;

namespace Sector.Desktop.UI;

/// <summary>Fabrique des contrôles : l'organisation des pages Windows, avec le thème et les contrôles standard d'Avalonia.</summary>
internal static class Ui
{
    /// <summary>Accent du bureau s'il est lisible sous du texte blanc, sinon le bleu de Sector.</summary>
    public static IBrush Accent { get; } = AccentBrush();
    public static readonly IBrush Screen = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128));
    public static readonly IBrush Nav = new SolidColorBrush(Color.FromArgb(16, 128, 128, 128));
    private static readonly IBrush CardBack = new SolidColorBrush(Color.FromArgb(22, 128, 128, 128)), CardBorder = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128));

    private static IBrush AccentBrush()
    {
        var c = Application.Current?.PlatformSettings?.GetColorValues().AccentColor1 ?? default;
        return new SolidColorBrush(c.A > 0 && ColorContrast.Ratio(c.R, c.G, c.B, 255, 255, 255) >= 4.5 ? c : Color.FromRgb(15, 118, 110));
    }

    // ── Textes ──

    public static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    public static TextBlock Bold(string text) { var t = Text(text); t.FontWeight = FontWeight.SemiBold; return t; }
    public static TextBlock Hint(string text) { var t = Text(text); t.Opacity = 0.75; return t; }
    public static TextBlock Section(string text) { var t = Bold(text); t.FontSize = 16; return t; }
    public static TextBlock Heading(string text) { var t = Bold(text); t.FontSize = 26; t.Margin = new(0, 4, 0, 8); return t; }

    /// <summary>Texte modifié, signalé aussitôt (TextChanged arrive plus tard, après le rechargement de la page).</summary>
    public static void OnText(this TextBox box, Action changed) => box.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) changed(); };

    public static T Named<T>(this T c, string name) where T : Control { AutomationProperties.SetName(c, name); return c; }

    // ── Contrôles ──

    public static Button Btn(string text, Action click, string? accessible = null, bool primary = false)
    {
        var b = new Button { Content = text };
        if (primary) b.Classes.Add("accent");
        if (accessible is not null) b.Named(accessible);
        b.Click += (_, _) => click();
        return b;
    }

    public static Button Link(string text, Action click)
    {
        var b = Btn(text, click);
        b.Background = Brushes.Transparent;
        b.BorderThickness = default;
        b.Cursor = new Cursor(StandardCursorType.Hand);
        b.HorizontalAlignment = HorizontalAlignment.Right;
        return b;
    }

    public static ToggleSwitch Switch(string accessible, Action<bool> changed)
    {
        var s = new ToggleSwitch { OnContent = null, OffContent = null, HorizontalAlignment = HorizontalAlignment.Right }.Named(accessible);
        s.IsCheckedChanged += (_, _) => changed(s.IsChecked == true);
        return s;
    }

    public static StackPanel Stack(double spacing, params Control[] children)
    {
        var p = new StackPanel { Spacing = spacing };
        p.Children.AddRange(children);
        return p;
    }

    /// <summary>Contrôles côte à côte, qui passent à la ligne si la fenêtre est étroite.</summary>
    public static WrapPanel Row(params Control[] children)
    {
        var p = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        p.Children.AddRange(children);
        return p;
    }

    public static Border Card(params Control[] children) => new()
    {
        Background = CardBack, BorderBrush = CardBorder, BorderThickness = new(1), CornerRadius = new(8), Padding = new(16), Child = Stack(10, children),
    };

    /// <summary>Élément extensible à gauche, les autres à droite.</summary>
    public static Grid Line(Control left, params Control[] right)
    {
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new(GridLength.Star));
        g.Children.Add(left);
        foreach (var c in right)
        {
            g.ColumnDefinitions.Add(new(GridLength.Auto));
            Grid.SetColumn(c, g.ColumnDefinitions.Count - 1);
            c.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(c);
        }
        return g;
    }

    public static Grid Setting(string title, string? hint, Control editor) =>
        Line(hint is null ? Text(title) : Stack(2, Text(title), Hint(hint)), editor);

    /// <summary>Touches d'un raccourci, une case chacune.</summary>
    public static StackPanel KeyCaps(string? combo)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var keys = HotkeyLabels.KeyCaps(combo);
        foreach (var k in keys.Count == 0 ? ["—"] : keys)
            p.Children.Add(new Border { BorderBrush = CardBorder, BorderThickness = new(1), CornerRadius = new(4), Padding = new(6, 2), Child = new TextBlock { Text = k } });
        return p;
    }

    /// <summary>Icône de Sector : symbole S-Interlock.</summary>
    public static WindowIcon Icon(bool active)
    {
        IBrush top = new SolidColorBrush(active ? Color.FromRgb(15, 118, 110) : Color.FromRgb(142, 142, 147));
        IBrush bottom = new SolidColorBrush(active ? Color.FromRgb(20, 184, 166) : Color.FromArgb(102, 142, 142, 147));
        var topGeo = Geometry.Parse("M 18 6 L 52 6 A 4 4 0 0 1 56 10 L 56 14 A 4 4 0 0 1 52 18 L 22 18 A 2 2 0 0 0 20 20 L 20 24 A 2 2 0 0 0 22 26 L 26 26 A 2 2 0 0 1 28 28 L 28 36 A 2 2 0 0 1 26 38 L 18 38 A 10 10 0 0 1 8 28 L 8 16 A 10 10 0 0 1 18 6 Z");
        var bottomGeo = Geometry.Parse("M 46 58 L 12 58 A 4 4 0 0 1 8 54 L 8 50 A 4 4 0 0 1 12 46 L 42 46 A 2 2 0 0 0 44 44 L 44 40 A 2 2 0 0 0 42 38 L 38 38 A 2 2 0 0 1 36 36 L 36 28 A 2 2 0 0 1 38 26 L 46 26 A 10 10 0 0 1 56 36 L 56 48 A 10 10 0 0 1 46 58 Z");
        var bitmap = new RenderTargetBitmap(new PixelSize(64, 64));
        using (var g = bitmap.CreateDrawingContext())
        {
            g.DrawGeometry(top, null, topGeo);
            g.DrawGeometry(bottom, null, bottomGeo);
        }
        return new WindowIcon(bitmap);
    }

    // ── Boîtes de dialogue ──

    private static async Task<bool> Dialog(Window? owner, string title, Control content, string ok, string? cancel, Control? focus = null)
    {
        var w = new Window
        {
            Title = title, SizeToContent = SizeToContent.WidthAndHeight, MaxWidth = 560, CanResize = false, ShowInTaskbar = owner is null, Icon = Icon(true),
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            FlowDirection = L.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        bool accepted = false;
        var yes = Btn(ok, () => { accepted = true; w.Close(); }, primary: true);
        var buttons = Row(yes);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        yes.IsDefault = focus is not null || cancel is null;
        if (cancel is not null)
        {
            var no = Btn(cancel, w.Close);
            no.IsCancel = true;
            buttons.Children.Add(no);
            focus ??= no; // confirmation d'une action destructrice : Entrée ne doit pas la valider
        }
        else yes.IsCancel = true;
        w.Content = new Border { Padding = new(20), Child = Stack(16, content, buttons) };
        w.Opened += (_, _) => (focus ?? yes).Focus();
        if (owner is not null) await w.ShowDialog(owner);
        else
        {
            var closed = new TaskCompletionSource();
            w.Closed += (_, _) => closed.SetResult();
            w.Show();
            await closed.Task;
        }
        return accepted;
    }

    public static Task Info(Window? owner, string title, string text) => Dialog(owner, title, Text(text), L.T("Fermer"), null);

    public static Task<bool> Confirm(Window? owner, string text) => Dialog(owner, "Sector", Text(text), L.T("Oui"), L.T("Annuler"));

    /// <summary>Demande un texte ; null si l'utilisateur annule ou laisse le champ vide.</summary>
    public static async Task<string?> Ask(Window? owner, string title, string prompt, string value)
    {
        var box = new TextBox { Text = value, MinWidth = 320 }.Named(prompt);
        box.AttachedToVisualTree += (_, _) => box.SelectAll();
        return await Dialog(owner, title, Stack(8, Text(prompt), box), L.T("Enregistrer"), L.T("Annuler"), box) && !string.IsNullOrWhiteSpace(box.Text)
            ? box.Text.Trim() : null;
    }
}

/// <summary>Message d'état d'une page : vide, il ne prend pas de place ; annoncé par les lecteurs d'écran.</summary>
internal sealed class InfoBar : Border
{
    private readonly TextBlock _text = Ui.Text("");

    public InfoBar()
    {
        IsVisible = false;
        CornerRadius = new(6);
        BorderThickness = new(1, 1, 1, 1);
        Padding = new(12, 8);
        Child = _text;
        AutomationProperties.SetLiveSetting(_text, AutomationLiveSetting.Polite);
    }

    public void Show(string text, bool error = false)
    {
        IsVisible = text.Length > 0;
        BorderBrush = error ? Brushes.OrangeRed : Brushes.SeaGreen;
        _text.Text = text.Length == 0 ? "" : (error ? "⚠ " : "✓ ") + text;
    }
}

/// <summary>Liste en colonnes. Une ligne sans valeur est un titre de groupe, non sélectionnable.</summary>
internal sealed class Table : Grid
{
    internal sealed record Line(object? Value, bool Problem, params string[] Cells);

    private readonly (string Title, double Width)[] _columns;
    private readonly ListBox _list = new() { MinHeight = 60, Background = Brushes.Transparent };
    private bool _filling;

    public Table(string name, double height, params (string Title, double Width)[] columns)
    {
        _columns = columns;
        RowDefinitions = new("Auto,*");
        var header = Cells([.. columns.Select(c => c.Title)], t => { t.FontWeight = FontWeight.SemiBold; t.Opacity = 0.75; });
        header.Margin = new(12, 0);
        Children.Add(header);
        _list.Named(name);
        _list.Height = height;
        SetRow(_list, 1);
        Children.Add(_list);
        _list.SelectionChanged += (_, _) => { if (!_filling) SelectionChanged?.Invoke(); };
        _list.DoubleTapped += (_, _) => { if (Selected is not null) Activated?.Invoke(); };
        _list.KeyDown += (_, e) => { if (e.Key == Key.Enter && Selected is not null) { e.Handled = true; Activated?.Invoke(); } };
    }

    public event Action? SelectionChanged;
    /// <summary>Double-clic ou Entrée.</summary>
    public event Action? Activated;

    public double ListHeight { set => _list.Height = value; }
    public void FocusList() => ((Control?)(_list.SelectedItem as ListBoxItem) ?? _list).Focus();

    public object? Selected
    {
        get => (_list.SelectedItem as ListBoxItem)?.Tag;
        set => _list.SelectedItem = value is null ? null : _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => Equals(i.Tag, value));
    }

    /// <summary>Remplace les lignes en gardant la sélection ; sinon la première ligne si <paramref name="selectFirst"/>.</summary>
    public void Fill(IEnumerable<Line> lines, bool selectFirst)
    {
        var keep = Selected;
        bool focused = _list.IsKeyboardFocusWithin;
        _filling = true;
        try
        {
            _list.Items.Clear();
            foreach (var l in lines)
            {
                var item = new ListBoxItem
                {
                    Tag = l.Value, Padding = new(12, 6), IsEnabled = l.Value is not null,
                    Content = Cells(l.Cells, t => { if (l.Value is null) t.FontWeight = FontWeight.SemiBold; }),
                };
                if (l.Problem) item.Foreground = Brushes.OrangeRed;
                item.Named(string.Join(", ", l.Cells.Where(c => c.Length > 0)));
                _list.Items.Add(item);
            }
            Selected = keep;
            if (Selected is null && selectFirst) _list.SelectedItem = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is not null);
            if (focused) (_list.SelectedItem as ListBoxItem)?.Focus();
        }
        finally { _filling = false; }
    }

    private Grid Cells(string[] texts, Action<TextBlock> style)
    {
        var g = new Grid { ColumnSpacing = 12 };
        for (int i = 0; i < _columns.Length; i++)
        {
            g.ColumnDefinitions.Add(new(_columns[i].Width, GridUnitType.Star)); // largeurs proportionnelles
            if (i >= texts.Length) continue;
            var t = new TextBlock { Text = texts[i], TextTrimming = TextTrimming.CharacterEllipsis };
            style(t);
            SetColumn(t, i);
            g.Children.Add(t);
        }
        return g;
    }
}

/// <summary>Dessin d'un écran et de ses zones, à l'échelle du contrôle.</summary>
internal sealed class ZonesView : Control
{
    private static readonly IPen Edge = new Pen(Ui.Accent);
    private static readonly IBrush Fill = new SolidColorBrush(((ISolidColorBrush)Ui.Accent).Color, 0.35);
    private RectI _screen;
    private IReadOnlyList<RectI> _zones = [];
    private bool _numbers;

    public ZonesView() => FlowDirection = FlowDirection.LeftToRight; // un écran ne se lit pas de droite à gauche

    public void Set(RectI screen, IReadOnlyList<RectI> zones, bool numbers)
    {
        (_screen, _zones, _numbers) = (screen, zones, numbers);
        InvalidateVisual();
    }

    public override void Render(DrawingContext g)
    {
        if (_screen.IsEmpty) return;
        var t = PreviewTransform.Fit([_screen], (int)Bounds.Width, (int)Bounds.Height);
        var s = t.Apply(_screen);
        g.FillRectangle(Ui.Screen, new Rect(s.Left, s.Top, s.Width, s.Height));
        for (int i = 0; i < _zones.Count; i++)
        {
            var z = t.Apply(_zones[i]);
            if (z.Width < 3 || z.Height < 3) continue;
            g.DrawRectangle(Fill, Edge, new Rect(z.Left + 0.5, z.Top + 0.5, z.Width - 1, z.Height - 1));
            if (!_numbers) continue;
            var n = new FormattedText((i + 1).ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                Typeface.Default, 13, GetValue(TextBlock.ForegroundProperty));
            g.DrawText(n, new Point(z.Left + (z.Width - n.Width) / 2, z.Top + (z.Height - n.Height) / 2));
        }
    }
}

/// <summary>
/// Champ de capture d'un raccourci : on appuie sur la combinaison, elle s'affiche et est proposée. Échap annule, Retour
/// arrière ou Suppr (seuls) effacent, Tab passe au contrôle suivant.
/// </summary>
internal sealed class HotkeyBox : TextBox
{
    private string _value = "";

    protected override Type StyleKeyOverride => typeof(TextBox);

    public HotkeyBox()
    {
        IsReadOnly = true;
        Width = 280;
        PlaceholderText = L.T("Cliquez puis appuyez sur la combinaison");
        AutomationProperties.SetHelpText(this, L.T("Champ de capture : appuyez sur la combinaison de touches à utiliser. Échap annule, Retour arrière efface."));
    }

    /// <summary>Combinaison saisie (null = effacée).</summary>
    public event Action<Hotkey?>? Captured;
    /// <summary>Frappe refusée (touche non prise en charge, modificateur manquant).</summary>
    public event Action<string>? Rejected;
    public event Action? CaptureStarted, CaptureEnded;

    /// <summary>Valeur enregistrée (« Ctrl+Alt+Win+Z », ou vide).</summary>
    public string Value
    {
        get => _value;
        set { _value = value; if (!IsFocused) Text = HotkeyLabels.Display(value); }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e) { base.OnGotFocus(e); CaptureStarted?.Invoke(); }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        Text = HotkeyLabels.Display(_value);
        CaptureEnded?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var mods = Modifiers(e);
        if (e.Key == Key.Tab && mods is Core.KeyModifiers.None or Core.KeyModifiers.Shift) { base.OnKeyDown(e); return; }
        e.Handled = true;
        if (mods == Core.KeyModifiers.None && e.Key == Key.Escape) { Text = HotkeyLabels.Display(_value); return; }
        if (mods == Core.KeyModifiers.None && e.Key is Key.Back or Key.Delete) { Text = ""; Captured?.Invoke(null); return; }
        var r = HotkeyCapture.FromKeys(mods, VirtualKey(e.Key, e.PhysicalKey));
        Text = HotkeyLabels.Display(r.Display);
        if (r.State == CaptureState.Complete) Captured?.Invoke(r.Hotkey);
        else if (r.State == CaptureState.Invalid) Rejected?.Invoke(r.Error ?? L.T("Combinaison invalide."));
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (Text?.EndsWith('…') == true) Text = HotkeyLabels.Display(_value);
    }

    /// <summary>L'événement d'un modificateur ne le compte pas encore comme enfoncé.</summary>
    private static Core.KeyModifiers Modifiers(KeyEventArgs e)
    {
        var m = Core.KeyModifiers.None;
        if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) || e.Key is Key.LeftCtrl or Key.RightCtrl) m |= Core.KeyModifiers.Control;
        if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Alt) || e.Key is Key.LeftAlt or Key.RightAlt) m |= Core.KeyModifiers.Alt;
        if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift) || e.Key is Key.LeftShift or Key.RightShift) m |= Core.KeyModifiers.Shift;
        if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta) || e.Key is Key.LWin or Key.RWin) m |= Core.KeyModifiers.Win;
        return m;
    }

    /// <summary>Touche Avalonia → touche virtuelle de la configuration ; 0 si elle n'est pas prise en charge.</summary>
    private static int VirtualKey(Key key, PhysicalKey physical) => key switch
    {
        >= Key.A and <= Key.Z => 'A' + (key - Key.A),
        >= Key.F1 and <= Key.F24 => 0x70 + (key - Key.F1),
        Key.LeftCtrl or Key.RightCtrl => 0x11, Key.LeftAlt or Key.RightAlt => 0x12, Key.LeftShift or Key.RightShift => 0x10, Key.LWin or Key.RWin => 0x5B,
        Key.Enter => 0x0D, Key.Tab => 0x09, Key.Space => 0x20, Key.Escape => 0x1B, Key.Back => 0x08,
        Key.Left => 0x25, Key.Up => 0x26, Key.Right => 0x27, Key.Down => 0x28, Key.PageUp => 0x21, Key.PageDown => 0x22,
        Key.Home => 0x24, Key.End => 0x23, Key.Insert => 0x2D, Key.Delete => 0x2E,
        // Rangée des chiffres : sur un clavier AZERTY, la touche « 1 » donne « & » sans Maj.
        _ => physical is >= PhysicalKey.Digit0 and <= PhysicalKey.Digit9 ? '0' + (physical - PhysicalKey.Digit0) : 0,
    };
}
