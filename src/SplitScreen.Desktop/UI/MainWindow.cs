using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.Desktop.UI;

/// <summary>
/// Fenêtre principale : mêmes pages, recherche et raccourcis clavier que sous Windows. La fermer ne quitte pas SplitScreen.
/// Les pages sont créées à la première visite et rechargées 100 ms après un changement d'état.
/// </summary>
internal sealed class MainWindow : Window
{
    private static readonly string[] Order = MainPages.Order(wallpaper: false);

    private readonly DesktopHost _host;
    private readonly ListBox _nav = new() { Background = Brushes.Transparent }, _results = new() { IsVisible = false };
    private readonly TextBox _search = new();
    private readonly TextBlock _found = Ui.Hint("");
    private readonly ContentControl _page = new() { HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch };
    private readonly Dictionary<string, Page> _pages = new();
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly IReadOnlyList<SettingsSearch.Entry> _entries = MainPages.SearchEntries();
    private readonly string _statePath;
    private Size _normal;

    public MainWindow(DesktopHost host, string? page)
    {
        _host = host;
        _statePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(host.ConfigPath))!, "ui-state.json");
        Title = "SplitScreen";
        Icon = Ui.Icon(true);
        FlowDirection = L.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        (MinWidth, MinHeight) = (880, 600);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var state = UiState.Parse(TryRead(_statePath));
        bool restorable = state.Width >= MinWidth && state.Height >= MinHeight;
        _normal = restorable ? new(state.Width, state.Height) : new(1160, 800);
        (Width, Height) = (_normal.Width, _normal.Height);
        if (restorable && state.Maximized) WindowState = WindowState.Maximized;
        SizeChanged += (_, _) => { if (WindowState == WindowState.Normal) _normal = ClientSize; };

        _nav.Named(L.T("Navigation"));
        AutomationProperties.SetHelpText(_nav, L.F("Pages de SplitScreen (Ctrl+1 à Ctrl+{0})", Order.Length));
        foreach (var key in Order)
            _nav.Items.Add(new ListBoxItem { Content = MainPages.Title(key), CornerRadius = new(6), Margin = new(0, key == "options" ? 16 : 0, 0, 2) });
        _nav.SelectionChanged += (_, _) => { if (_nav.SelectedIndex >= 0) ShowPage(Order[_nav.SelectedIndex]); };

        _search.PlaceholderText = L.T("Rechercher un réglage");
        _search.Named(L.T("Rechercher un réglage"));
        AutomationProperties.SetHelpText(_search, L.T("Tapez quelques lettres, flèche bas pour choisir, Entrée pour ouvrir (Ctrl+F)"));
        _search.OnText(UpdateResults);
        _search.AddHandler(KeyDownEvent, OnSearchKey, RoutingStrategies.Tunnel);
        _results.Named(L.T("Résultats de la recherche"));
        _results.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; OpenResult(); }
            else if (e.Key == Key.Escape) { e.Handled = true; _search.Focus(); }
        };
        _results.Tapped += (_, _) => OpenResult();
        _found.IsVisible = false;
        AutomationProperties.SetLiveSetting(_found, AutomationLiveSetting.Polite);

        var left = new Border { Width = 260, Background = Ui.Nav, Padding = new(12), Child = Ui.Stack(8, _search, _found, _results, _nav) };
        DockPanel.SetDock(left, Dock.Left);
        Content = new DockPanel { Children = { left, _page } };

        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        Opened += (_, _) => (_nav.SelectedItem as ListBoxItem)?.Focus();
        // Une capture de raccourci ne doit pas laisser les raccourcis coupés quand on passe à une autre fenêtre.
        Deactivated += (_, _) => { if (FocusManager?.GetFocusedElement() is HotkeyBox) _nav.Focus(); host.Commands.ResumeHotkeys(); };
        _refresh.Tick += (_, _) => { _refresh.Stop(); (_page.Content as Page)?.Reload(); };
        host.Engine.StateChanged += _refresh.Start;
        Closing += (_, _) => SaveState();
        Closed += (_, _) =>
        {
            host.Engine.StateChanged -= _refresh.Start;
            _refresh.Stop();
            host.Commands.ResumeHotkeys();
        };
        _nav.SelectedIndex = Math.Max(0, Array.IndexOf(Order, page ?? state.Page));
    }

    private static string? TryRead(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (IOException) { return null; }
    }

    private void SaveState()
    {
        var state = new UiState
        {
            Width = (int)_normal.Width, Height = (int)_normal.Height, Maximized = WindowState == WindowState.Maximized,
            Page = Order[Math.Max(0, _nav.SelectedIndex)],
        };
        try { File.WriteAllText(_statePath, state.Serialize()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("État de la fenêtre : " + ex.Message); }
    }

    /// <summary>Affiche une page (clé) ; inconnue = accueil.</summary>
    public void ShowPage(string key)
    {
        int index = Math.Max(0, Array.IndexOf(Order, key));
        key = Order[index];
        if (_nav.SelectedIndex != index) { _nav.SelectedIndex = index; return; } // rappelle ShowPage
        var sw = Stopwatch.StartNew();
        if (!_pages.TryGetValue(key, out var page))
        {
            page = _pages[key] = key switch
            {
                "home" => new HomePage(_host), "screens" => new ScreensPage(_host), "hotkeys" => new HotkeysPage(_host),
                "rules" => new RulesPage(_host), "workspaces" => new WorkspacesPage(_host), _ => new OptionsPage(_host),
            };
            page.Navigate += ShowPage;
        }
        page.Reload();
        _page.Content = page;
        Title = "SplitScreen — " + MainPages.Title(key);
        Log.Debug($"Page {key} : prête en {sw.ElapsedMilliseconds} ms.");
    }

    // ── Recherche ──

    private void UpdateResults()
    {
        bool searching = _search.Text?.Trim().Length > 0;
        var found = SettingsSearch.Find(_search.Text, _entries).Take(6).ToList();
        _results.ItemsSource = found.Select(e => new ListBoxItem
        {
            Tag = e, Padding = new(10, 6), Content = Ui.Stack(0, Ui.Text(e.Text), Ui.Hint(MainPages.Title(e.Page))),
        }.Named(e.Text)).ToList();
        _results.IsVisible = found.Count > 0;
        _found.IsVisible = searching;
        _found.Text = !searching ? "" : found.Count == 0 ? L.T("Aucun réglage trouvé")
            : found.Count > 1 ? L.F("{0} résultats", found.Count) : L.F("{0} résultat", found.Count);
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when _results.ItemCount > 0:
                _results.SelectedIndex = 0;
                (_results.SelectedItem as ListBoxItem)?.Focus();
                break;
            case Key.Enter:
                if (_results.ItemCount > 0 && _results.SelectedIndex < 0) _results.SelectedIndex = 0;
                OpenResult();
                break;
            case Key.Escape when _search.Text?.Length > 0: _search.Text = ""; break;
            default: return;
        }
        e.Handled = true;
    }

    private void OpenResult()
    {
        if ((_results.SelectedItem as ListBoxItem)?.Tag is not SettingsSearch.Entry entry) return;
        _search.Text = "";
        ShowPage(entry.Page);
        // une fois la page mise en place : avant, elle ne peut ni défiler ni recevoir le focus
        Dispatcher.UIThread.Post(() => _pages[entry.Page].Reveal(entry.Target ?? entry.Text), DispatcherPriority.Background);
    }

    /// <summary>Ctrl+1..6 : page ; Ctrl+Tab, Ctrl+Maj+Tab : page suivante, précédente ; Ctrl+F : recherche.</summary>
    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Source is HotkeyBox || !e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) || e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Alt)) return;
        // Touche physique : sur un clavier AZERTY, la touche « 1 » donne « & » sans Maj.
        if (e.PhysicalKey is >= PhysicalKey.Digit1 and <= PhysicalKey.Digit6) _nav.SelectedIndex = e.PhysicalKey - PhysicalKey.Digit1;
        else if (e.Key == Key.F) { _search.Focus(); _search.SelectAll(); }
        else if (e.Key == Key.Tab)
            _nav.SelectedIndex = (_nav.SelectedIndex + (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift) ? -1 : 1) + Order.Length) % Order.Length;
        else return;
        e.Handled = true;
    }
}
