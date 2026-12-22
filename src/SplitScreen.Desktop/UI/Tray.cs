using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.Desktop.UI;

/// <summary>
/// Icône de notification et son menu, le même que sous Windows. Le bureau dessine le menu : il est reconstruit à chaque
/// changement d'état. Clic : ouvrir SplitScreen.
/// </summary>
internal sealed class Tray : IDisposable
{
    private readonly DesktopHost _host;
    private readonly TrayIcon _icon;
    private readonly WindowIcon _active = Ui.Icon(true), _paused = Ui.Icon(false);
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(100) };

    public Tray(DesktopHost host)
    {
        _host = host;
        _icon = new TrayIcon { Icon = _active, ToolTipText = "SplitScreen" };
        _icon.Clicked += (_, _) => Cmd.OpenMainWindow();
        TrayIcon.SetIcons(Application.Current!, [_icon]);
        _refresh.Tick += (_, _) => Build();
        Engine.StateChanged += _refresh.Start;
        Build();
    }

    private ZoneEngine Engine => _host.Engine;
    private AppConfig Config => _host.Config;
    private AppCommands Cmd => _host.Commands;

    private static NativeMenuItem Item(string text, Action? click = null, bool? check = null, bool enabled = true)
    {
        var i = new NativeMenuItem(text.Replace("_", "__")) { IsEnabled = enabled }; // « _ » annonce une touche d'accès
        if (check is { } on) { i.ToggleType = MenuItemToggleType.CheckBox; i.IsChecked = on; }
        if (click is not null) i.Click += (_, _) => click();
        return i;
    }

    private static NativeMenuItem Sub(string text, params IEnumerable<NativeMenuItemBase> items)
    {
        var menu = new NativeMenu();
        foreach (var i in items) menu.Items.Add(i);
        var item = Item(text);
        item.Menu = menu;
        return item;
    }

    private static NativeMenuItemSeparator Line() => new();

    private void Build()
    {
        _refresh.Stop();
        bool paused = Engine.Paused;
        _icon.Icon = paused ? _paused : _active;
        _icon.ToolTipText = paused ? L.T("SplitScreen (en pause)") : "SplitScreen";
        int active = Engine.MonitorStates.Count(m => !m.Layout.IsFull && !Engine.IsSuspended(m));
        var menu = new NativeMenu();
        void Add(params NativeMenuItemBase[] items) { foreach (var i in items) menu.Items.Add(i); }

        Add(Item(L.T("Ouvrir SplitScreen"), () => Cmd.OpenMainWindow()),
            Item(paused ? L.T("SplitScreen · en pause")
                : active > 1 ? L.F("SplitScreen · zones actives sur {0} écrans", active) : L.F("SplitScreen · zones actives sur {0} écran", active), enabled: false),
            Item(paused ? L.T("Reprendre") : L.T("Mettre en pause"), () => Cmd.SetPaused(!Engine.Paused)),
            Line());
        foreach (var ms in Engine.MonitorStates)
            Add(Sub(ms.Label,
            [
                .. Config.AllLayouts().Select(l => Item(l.Name, () => On(ms, m => Cmd.SetLayout(m, l.Id)), ms.Layout.Id == l.Id)),
                Line(),
                Item(L.T("Écran entier temporaire (zones suspendues)"), () => On(ms, Cmd.ToggleZones), Engine.IsSuspended(ms), !ms.Layout.IsFull),
                Item(L.T("Créer / modifier une disposition…"), () => On(ms, m => Cmd.EditLayout(m, null))),
                Item(L.T("Montrer les zones"), () => On(ms, Cmd.FlashMonitor)),
            ]));
        Add(Item(L.T("Afficher les zones"), Cmd.ShowAllZones), Snapshots(), Rules(), Line());
        Add(Sub(L.T("Bouton Agrandir"), Cmd.MaximizeModes.Select(m => Item(m.Text, () => Cmd.SetMaximizeMode(m.Mode), Cmd.IsMaximizeMode(m.Mode)))),
            Sub(L.T("Options"),
                Sub(L.T("Marge entre zones"), new[] { 0, 4, 8, 12, 16, 24 }.Select(g => Item($"{g} px", () => Cmd.SetGap(g), Config.Gap == g))),
                Line(),
                Item(L.T("Démarrer SplitScreen à l'ouverture de session"), () => Cmd.SetAutoStart(!Cmd.AutoStartEnabled), Cmd.AutoStartEnabled),
                Item(L.T("Démarrer réduit dans la zone de notification"), () => Cmd.SetStartMinimized(!Config.StartMinimized), Config.StartMinimized),
                Line(),
                Sub(L.T("Configuration"),
                    Item(L.T("Ouvrir config.json"), Cmd.OpenConfigFile),
                    Item(L.T("Recharger la configuration"), Cmd.ReloadConfig),
                    Item(L.T("Ouvrir les journaux"), Cmd.OpenLogs)),
                Item(L.T("Aide — raccourcis"), () => _ = Ui.Info(null, L.T("SplitScreen — raccourcis"), Cmd.HelpText().Replace("\t", "  —  ")))),
            Line(),
            Item(L.T("Quitter"), Cmd.Exit));
        _icon.Menu = menu;
    }

    /// <summary>L'écran a pu changer de disposition depuis la construction du menu.</summary>
    private void On(MonitorState ms, Action<MonitorState> action) { if (Cmd.Monitor(ms.Id) is { } now) action(now); }

    private NativeMenuItem Snapshots() => Sub(L.T("Espaces de travail"),
    [
        Item(L.T("Enregistrer l'espace actuel…"), () => _ = SaveSnapshot(_host, null)),
        Line(),
        .. Config.Snapshots.Select(s => Sub(L.F("{0} ({1} fenêtres)", s.Name, s.Entries.Count),
            Item(L.T("Restaurer"), () => Cmd.RestoreSnapshot(s)),
            Item(L.T("Remplacer par l'espace actuel"), () => Cmd.ReplaceSnapshot(s)),
            Item(L.T("Supprimer"), () => Cmd.DeleteSnapshot(s)))),
        Item(L.T("Gérer les espaces…"), () => Cmd.OpenMainWindow("workspaces")),
    ]);

    /// <summary>Demande un nom et enregistre l'espace actuel ; null si l'utilisateur renonce.</summary>
    public static async Task<Snapshot?> SaveSnapshot(DesktopHost host, Window? owner)
    {
        var name = await Ui.Ask(owner, L.T("Enregistrer l'espace de travail"), L.T("Nom de l'espace (ex. « Dev ») :"), L.F("Espace {0}", host.Config.Snapshots.Count + 1));
        if (name is null) return null;
        if (SnapshotOps.NameTaken(host.Config, name) && !await Ui.Confirm(owner, L.F("L'espace « {0} » existe déjà. Le remplacer ?", name))) return null;
        return host.Commands.SaveSnapshot(name, null);
    }

    private NativeMenuItem Rules() => Sub(L.T("Règles par application"),
    [
        Item(L.T("Toujours ouvrir l'application active dans sa zone actuelle"), () => AddRuleFromActive(ignore: false)),
        Item(L.T("Ne jamais gérer l'application active"), () => AddRuleFromActive(ignore: true)),
        Line(),
        .. Config.Rules.Select(r => Sub(RuleLogic.Describe(r), Item(L.T("Supprimer"), () => Cmd.DeleteRule(r)))),
        Item(L.T("Gérer les règles…"), () => Cmd.OpenMainWindow("rules")),
    ]);

    private void AddRuleFromActive(bool ignore)
    {
        if (Cmd.AddRuleFromActive(_host.LastActiveWindow, ignore) is { } done) _host.Notify(L.T("Règle ajoutée"), done);
        else _host.Notify(L.T("Règles"), L.T("Activez d'abord la fenêtre de l'application, puis ouvrez le menu."));
    }

    public void Dispose()
    {
        Engine.StateChanged -= _refresh.Start;
        _refresh.Stop();
        _icon.IsVisible = false;
        _icon.Dispose();
    }
}
