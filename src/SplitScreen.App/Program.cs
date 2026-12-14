using SplitScreen.App.Engine;
using SplitScreen.App.Native;
using SplitScreen.App.UI;
using SplitScreen.Core;

namespace SplitScreen.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? configPath = null, logDir = null, testWindow = null;
        bool verbose = false, exit = false, editor = false, ui = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--config" when i + 1 < args.Length: configPath = args[++i]; break;
                case "--log-dir" when i + 1 < args.Length: logDir = args[++i]; break;
                case "--verbose": verbose = true; break;
                case "--exit": exit = true; break;
                case "--editor": editor = true; break;
                case "--ui": ui = true; break;
                case "--test-window" when i + 1 < args.Length: testWindow = args[++i]; break;
            }
        }
        if (exit) return MessageWindow.PostExit() ? 0 : 1;
        if (testWindow is not null) return TestWindow.Run(testWindow);
        bool customConfig = configPath is not null;
        configPath ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SplitScreen", "config.json");
        logDir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SplitScreen", "logs");

        using var mutex = new Mutex(true, @"Local\SplitScreen.Instance", out bool first);
        if (!first && editor) return MessageWindow.PostEditor() ? 0 : 1;
        if (!first)
        {
            // Relancer l'exe ouvre la fenêtre de l'instance existante (une configuration de test reste silencieuse).
            if (customConfig && !ui) return 2;
            var open = MessageWindow.PostOpen();
            if (open == MessageWindow.OpenResult.Opened) return 0;
            MessageBox.Show(open == MessageWindow.OpenResult.Blocked
                    ? "SplitScreen est déjà lancé en administrateur : Windows l'empêche de répondre à ce lancement.\n" +
                      "Double-cliquez sur son icône dans la zone de notification pour ouvrir sa fenêtre."
                    : "SplitScreen est déjà lancé (icône dans la zone de notification).",
                "SplitScreen", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 2;
        }

        Log.Init(logDir);
        Log.Verbose = verbose;
        Log.Info($"Démarrage SplitScreen {Application.ProductVersion} (admin={WindowOps.IsProcessElevated()}, config={configPath})");
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // SPLITSCREEN_THEME=light|dark : force un thème (captures de test sans toucher au réglage de Windows).
        Application.SetColorMode(Environment.GetEnvironmentVariable("SPLITSCREEN_THEME")?.ToLowerInvariant() switch
        {
            "light" => SystemColorMode.Classic,
            "dark" => SystemColorMode.Dark,
            _ => SystemColorMode.System,
        });
        Application.ThreadException += (_, e) => Log.Error("Exception non gérée (UI)", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Exception non gérée", e.ExceptionObject as Exception);

        using var context = new SplitScreenContext(configPath);
        if (editor) context.OpenEditor();
        if (ui) context.OpenMainWindow(null);
        Application.Run(context);
        Log.Info("Arrêt.");
        return 0;
    }
}

/// <summary>Assemble configuration, moteur, raccourcis et icône de notification.</summary>
internal sealed class SplitScreenContext : ApplicationContext
{
    private readonly string _configPath;
    private readonly MessageWindow _messages = new();
    private readonly HotkeyManager _hotkeys;
    private readonly ZoneEngine _engine;
    private readonly TrayController _tray;
    private readonly AppCommands _commands;
    private MainForm? _main;
    private bool _disposed;

    public AppConfig Config => _engine.Config;
    public string ConfigPath => _configPath;
    public ZoneEngine Engine => _engine;
    public HotkeyManager Hotkeys => _hotkeys;
    public AppCommands Commands => _commands;
    public Icon AppIcon => _tray.AppIcon;

    public SplitScreenContext(string configPath)
    {
        _configPath = configPath;
        bool firstRun = !File.Exists(configPath);
        var loaded = ConfigStore.Load(configPath);
        foreach (var w in loaded.Warnings) Log.Warn("Configuration : " + w);

        _engine = new ZoneEngine(loaded.Config);
        _hotkeys = new HotkeyManager(_messages.Handle);
        _engine.ConfigChanged += SaveConfig;
        _engine.SwapModeChanged += on => _hotkeys.SetSwapKeys(on);
        _messages.DisplayChanged += _engine.OnDisplayChanged;
        _messages.Hotkey += OnHotkey;
        _messages.ExitRequested += Exit;
        _messages.EditorRequested += OpenEditor;
        _messages.OpenRequested += () => OpenMainWindow(null);
        if (Log.Verbose) _messages.CaptionTargetRequested += _engine.SetCaptionTestTarget; // tests silencieux (--verbose) uniquement
        if (loaded.Migrated) SaveConfig();

        _commands = new AppCommands(this);
        _tray = new TrayController(this);
        _engine.Notify += msg => _tray.Balloon("SplitScreen", msg, ToolTipIcon.Warning);
        _engine.Start();

        var problems = _hotkeys.RegisterAll(Config);
        if (problems.Count > 0) _tray.Balloon("Raccourcis", string.Join("\n", problems.Take(4)), ToolTipIcon.Warning);
        else if (firstRun)
            _tray.Balloon("SplitScreen est actif",
                $"{DefaultHotkeys.Mod}+Espace : voir les zones · +PgSuiv : changer de disposition · clic droit sur l'icône : menu.",
                ToolTipIcon.Info);
        if (loaded.Warnings.Count > 0) _tray.Balloon("Configuration", string.Join("\n", loaded.Warnings.Take(3)), ToolTipIcon.Warning);
    }

    private void OnHotkey(int id)
    {
        var (action, snapshot, swapDir, swapCancel) = _hotkeys.Resolve(id);
        if (action is { } a) _engine.OnHotkey(a);
        else if (snapshot is not null && !_engine.Paused) _engine.RestoreSnapshot(snapshot);
        else if (swapDir is not null || swapCancel) _engine.OnSwapArrow(swapDir);
    }

    public void SaveConfig()
    {
        try { ConfigStore.Save(_configPath, Config); }
        catch (Exception ex)
        {
            Log.Error("Enregistrement de la configuration", ex);
            _tray?.Balloon("SplitScreen", $"Impossible d'enregistrer la configuration : {ex.Message}", ToolTipIcon.Error);
        }
    }

    public void Balloon(string title, string text, ToolTipIcon icon) => _tray.Balloon(title, text, icon);

    /// <summary>Ouvre (ou ramène au premier plan) la fenêtre principale, éventuellement sur une page.</summary>
    public void OpenMainWindow(string? page)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (_main is { IsDisposed: false })
        {
            if (page is not null) _main.ShowPage(page);
            if (_main.WindowState == FormWindowState.Minimized) _main.WindowState = FormWindowState.Normal;
            _main.Show();
            Win32.Activate(_main.Handle);
            return;
        }
        _main = new MainForm(this, page);
        _main.Shown += (_, _) => Log.Info($"Fenêtre principale ouverte en {sw.ElapsedMilliseconds} ms.");
        // Fermer = cacher l'interface sans quitter : la fenêtre est libérée pour ne rien coûter en arrière-plan.
        _main.FormClosed += (_, _) => { _main = null; GC.Collect(); GC.WaitForPendingFinalizers(); };
        _main.Show();
        Win32.Activate(_main.Handle);
    }

    /// <summary>Relit config.json (modifiée à la main) et réapplique tout.</summary>
    public void ReloadConfig()
    {
        var loaded = ConfigStore.Load(_configPath);
        _engine.Config = loaded.Config;
        _engine.ApplyConfigChange();
        var problems = _hotkeys.RegisterAll(Config);
        var all = loaded.Warnings.Concat(problems).ToList();
        _tray.Balloon("Configuration rechargée", all.Count == 0 ? "Aucun problème." : string.Join("\n", all.Take(4)),
            all.Count == 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);
    }

    /// <summary>Réenregistre les raccourcis (après ajout d'un instantané avec raccourci, par exemple).</summary>
    public void ReregisterHotkeys()
    {
        var problems = _hotkeys.RegisterAll(Config);
        if (problems.Count > 0) _tray.Balloon("Raccourcis", string.Join("\n", problems.Take(4)), ToolTipIcon.Warning);
    }

    /// <summary>Ouvre l'éditeur pour l'écran sous le curseur.</summary>
    public void OpenEditor()
    {
        var hMon = Monitors.FromCursor();
        var ms = _engine.MonitorStates.FirstOrDefault(m => m.Info.Handle == hMon) ?? _engine.Primary;
        if (ms is not null) LayoutEditorForm.Open(this, ms);
    }

    public void Exit()
    {
        try { _engine.Paused = true; _engine.ReleaseWindows(); }
        catch (Exception ex) { Log.Error("Libération des fenêtres", ex); }
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _main?.Dispose();
            _hotkeys.Dispose();
            _engine.Dispose();
            _tray.Dispose();
            _messages.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Fenêtre ordinaire redimensionnable, utilisée par le test de fumée (--test-window "titre").</summary>
internal static class TestWindow
{
    public static int Run(string title)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        using var f = new Form { Text = title, StartPosition = FormStartPosition.Manual, Location = new Point(200, 200), Size = new Size(640, 420) };
        f.Controls.Add(new Label { Text = "Fenêtre de test SplitScreen", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter });
        Application.Run(f);
        return 0;
    }
}
