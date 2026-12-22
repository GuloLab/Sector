using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using SplitScreen.Core;
using SplitScreen.Desktop.UI;
using SplitScreen.Engine;

namespace SplitScreen.Desktop;

/// <summary>Assemble configuration, moteur, raccourcis et icône de notification (équivalent de SplitScreenContext sous Windows).</summary>
internal sealed class DesktopHost : IAppHost
{
    private readonly IClassicDesktopStyleApplicationLifetime _lifetime;
    private readonly IDesktopPlatform _platform;
    private readonly HotkeyManager _hotkeys;
    private readonly Tray _tray;
    private readonly PosixSignalRegistration[] _signals;
    private MainWindow? _main;
    private EditorWindow? _editor;
    private bool _exiting;

    public string ConfigPath { get; }
    public ZoneEngine Engine { get; }
    public AppCommands Commands { get; }
    public AppConfig Config => Engine.Config;
    /// <summary>Fenêtre à laquelle s'appliquent les actions du menu de l'icône.</summary>
    public nint LastActiveWindow => _platform.LastActive;

    public DesktopHost(Options options, IClassicDesktopStyleApplicationLifetime lifetime, IDesktopPlatform platform)
    {
        _lifetime = lifetime;
        ConfigPath = options.ConfigPath;
        bool firstRun = !File.Exists(ConfigPath);
        var loaded = ConfigStore.Load(ConfigPath);
        foreach (var w in loaded.Warnings) Log.Warn("Configuration : " + w);

        _platform = platform;
        Engine = new ZoneEngine(loaded.Config, _platform);
        _hotkeys = new HotkeyManager(_platform);
        Engine.ConfigChanged += SaveConfig;
        Engine.SwapModeChanged += _hotkeys.SetSwapKeys;
        _platform.HotkeyPressed += OnHotkey;
        if (loaded.Migrated) SaveConfig();

        Commands = new AppCommands(Engine, _hotkeys, _platform, this);
        _tray = new Tray(this);
        Engine.Notify += msg => Notify("SplitScreen", msg);
        Engine.Start();

        var problems = _hotkeys.RegisterAll(Config);
        if (problems.Count > 0) Notify(L.T("Raccourcis"), string.Join("\n", problems.Take(4)));
        else if (firstRun)
            Notify(L.T("SplitScreen est actif"),
                L.F("{0}+Espace : voir les zones · +PgSuiv : changer de disposition · clic droit sur l'icône : menu.", HotkeyLabels.Display(DefaultHotkeys.Mod)));
        if (loaded.Warnings.Count > 0) Notify(L.T("Configuration"), string.Join("\n", loaded.Warnings.Take(3)));

        DesktopServices.RefreshAutoStart();
        SingleInstance.Listen(OnCommand);
        // Fermeture de session ou Ctrl+C : même sortie propre que le menu.
        _signals = [.. new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGHUP }.Select(s =>
            PosixSignalRegistration.Create(s, c => { c.Cancel = true; Dispatcher.UIThread.Post(Exit); }))];
        if (options.Editor) OnCommand("editor");
        if (Startup.OpensWindow(options.Ui, options.Startup, options.CustomConfig, options.Editor, Config.StartMinimized)) OpenMainWindow(null);
    }

    private void OnCommand(string command)
    {
        switch (command)
        {
            case "open": OpenMainWindow(null); break;
            case "exit": Exit(); break;
            case "editor":
                var cursor = _platform.MonitorFromCursor();
                if ((Engine.MonitorStates.FirstOrDefault(m => m.Info.Handle == cursor) ?? Engine.Primary) is { } ms) OpenEditor(ms, null);
                break;
        }
    }

    private void OnHotkey(int id)
    {
        var (action, snapshot, swapDir, swapCancel) = _hotkeys.Resolve(id);
        if (action is { } a) Engine.OnHotkey(a);
        else if (snapshot is not null && !Engine.Paused) Engine.RestoreSnapshot(snapshot);
        else if (swapDir is not null || swapCancel) Engine.OnSwapArrow(swapDir);
    }

    /// <summary>Notification du bureau ; message à l'écran si « notify-send » manque.</summary>
    public void Notify(string title, string text)
    {
        if (!Launch("notify-send", "--app-name=SplitScreen", "--", title, text) && Engine.Primary is { } m) _platform.ShowMessage(m, text.Split('\n')[0]);
    }

    private static bool Launch(string program, params string[] args)
    {
        try { Process.Start(new ProcessStartInfo(program, args) { UseShellExecute = false })?.Dispose(); return true; }
        catch (Win32Exception) { return false; } // programme absent
    }

    // ── IAppHost ──

    public void SaveConfig()
    {
        try { ConfigStore.Save(ConfigPath, Config); }
        catch (Exception ex)
        {
            Log.Error("Enregistrement de la configuration", ex);
            Notify("SplitScreen", L.F("Impossible d'enregistrer la configuration : {0}", ex.Message));
        }
    }

    public void ReloadConfig()
    {
        var loaded = ConfigStore.Load(ConfigPath);
        if (loaded.Error is not null) { Notify(L.T("Configuration"), L.F("Configuration illisible, réglages en cours gardés : {0}", loaded.Error)); return; }
        Engine.Config = loaded.Config;
        Engine.ApplyConfigChange();
        var all = loaded.Warnings.Concat(_hotkeys.RegisterAll(Config)).ToList();
        Notify(L.T("Configuration rechargée"), all.Count == 0 ? L.T("Aucun problème.") : string.Join("\n", all.Take(4)));
    }

    public void OpenMainWindow(string? page)
    {
        if (_main is null)
        {
            var sw = Stopwatch.StartNew();
            _main = new MainWindow(this, page);
            _main.Opened += (_, _) => Log.Info($"Fenêtre principale ouverte en {sw.ElapsedMilliseconds} ms.");
            // Fermer = cacher l'interface sans quitter : la fenêtre est libérée pour ne rien coûter en arrière-plan.
            _main.Closed += (_, _) => { _main = null; Dispatcher.UIThread.Post(() => GC.Collect(2, GCCollectionMode.Aggressive), DispatcherPriority.Background); };
            _main.Show();
        }
        else if (page is not null) _main.ShowPage(page);
        _main.Activate();
    }

    public void OpenEditor(MonitorState monitor, string? layoutId)
    {
        if (_editor is null)
        {
            _editor = new EditorWindow(this, monitor, layoutId);
            _editor.Closed += (_, _) => _editor = null;
            _editor.Show();
        }
        else if (layoutId is not null) _editor.Preselect(layoutId);
        _editor.Activate();
    }

    public void OpenPath(string path)
    {
        if (!Launch("xdg-open", path)) Notify("SplitScreen", path);
    }

    /// <summary>Ouvre un message dans la messagerie ; faux si le bureau ne sait pas le faire.</summary>
    public bool OpenMail(string address) => Launch("xdg-open", "mailto:" + address);

    public void Restart() { Program.RestartRequested = true; Exit(); }

    public void Exit()
    {
        if (_exiting) return;
        _exiting = true;
        try { Engine.Paused = true; Engine.ReleaseWindows(); }
        catch (Exception ex) { Log.Error("Libération des fenêtres", ex); }
        foreach (var s in _signals) s.Dispose();
        _tray.Dispose();
        _hotkeys.Dispose();
        Engine.Dispose();
        _platform.Dispose();
        _lifetime.Shutdown();
    }
}
