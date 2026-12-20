using SplitScreen.App.Native;
using SplitScreen.App.UI;
using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.App;

internal static class Program
{
    /// <summary>Relancer SplitScreen après l'arrêt (changement de langue).</summary>
    internal static bool RestartRequested;

    /// <summary>Clé « language » de config.json, lue sans charger la configuration (null si absente ou illisible).</summary>
    private static string? PeekLanguage(string configPath)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(configPath));
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.NameEquals("language") && p.Value.ValueKind == System.Text.Json.JsonValueKind.String) return p.Value.GetString();
        }
        catch (Exception) { }
        return null;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string? configPath = null, logDir = null, testWindow = null;
        bool verbose = false, noActivate = false, exit = false, editor = false, ui = false;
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
                case "--no-activate": noActivate = true; break; // avec --test-window
            }
        }
        if (exit) return MessageWindow.PostExit() ? 0 : 1;
        if (testWindow is not null) return TestWindow.Run(testWindow, noActivate);
        bool customConfig = configPath is not null;
        configPath ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SplitScreen", "config.json");
        logDir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SplitScreen", "logs");
        // Langue fixée avant tout texte affiché (y compris les noms des dispositions, lus au chargement de la config).
        L.Init(PeekLanguage(configPath));

        using var mutex = new Mutex(true, @"Local\SplitScreen.Instance", out bool first);
        if (!first && editor) return MessageWindow.PostEditor() ? 0 : 1;
        if (!first)
        {
            // Relancer l'exe ouvre la fenêtre de l'instance existante (une configuration de test reste silencieuse).
            if (customConfig && !ui) return 2;
            var open = MessageWindow.PostOpen();
            if (open == MessageWindow.OpenResult.Opened) return 0;
            MessageBox.Show(open == MessageWindow.OpenResult.Blocked
                    ? L.T("SplitScreen est déjà lancé en administrateur : Windows l'empêche de répondre à ce lancement.\nDouble-cliquez sur son icône dans la zone de notification pour ouvrir sa fenêtre.")
                    : L.T("SplitScreen est déjà lancé (icône dans la zone de notification)."),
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
        if (RestartRequested && Environment.ProcessPath is { } exe)
        {
            // Libérer l'instance unique avant de relancer, sinon la nouvelle instance se contenterait d'ouvrir celle-ci.
            mutex.ReleaseMutex();
            var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
            if (customConfig) { psi.ArgumentList.Add("--config"); psi.ArgumentList.Add(configPath); }
            psi.ArgumentList.Add("--ui");
            System.Diagnostics.Process.Start(psi);
        }
        return 0;
    }
}

/// <summary>Assemble configuration, moteur, raccourcis et icône de notification.</summary>
internal sealed class SplitScreenContext : ApplicationContext, IAppHost
{
    private readonly string _configPath;
    private readonly MessageWindow _messages = new();
    private readonly WindowsPlatform _platform;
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

        _platform = new WindowsPlatform(_messages);
        _engine = new ZoneEngine(loaded.Config, _platform);
        _hotkeys = new HotkeyManager(_platform);
        _engine.ConfigChanged += SaveConfig;
        _engine.SwapModeChanged += on => _hotkeys.SetSwapKeys(on);
        _platform.HotkeyPressed += OnHotkey;
        _messages.ExitRequested += Exit;
        _messages.EditorRequested += OpenEditor;
        _messages.OpenRequested += () => OpenMainWindow(null);
        if (Log.Verbose) _messages.CaptionTargetRequested += _engine.SetCaptionTestTarget; // tests silencieux (--verbose) uniquement
        if (loaded.Migrated) SaveConfig();

        _commands = new AppCommands(_engine, _hotkeys, _platform, this);
        _tray = new TrayController(this);
        _engine.Notify += msg => _tray.Balloon("SplitScreen", msg, ToolTipIcon.Warning);
        _engine.Start();

        var problems = _hotkeys.RegisterAll(Config);
        if (problems.Count > 0) _tray.Balloon(L.T("Raccourcis"), string.Join("\n", problems.Take(4)), ToolTipIcon.Warning);
        else if (firstRun)
            _tray.Balloon(L.T("SplitScreen est actif"),
                L.F("{0}+Espace : voir les zones · +PgSuiv : changer de disposition · clic droit sur l'icône : menu.", DefaultHotkeys.Mod),
                ToolTipIcon.Info);
        if (loaded.Warnings.Count > 0) _tray.Balloon(L.T("Configuration"), string.Join("\n", loaded.Warnings.Take(3)), ToolTipIcon.Warning);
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
            _tray?.Balloon("SplitScreen", L.F("Impossible d'enregistrer la configuration : {0}", ex.Message), ToolTipIcon.Error);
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
        _tray.Balloon(L.T("Configuration rechargée"), all.Count == 0 ? L.T("Aucun problème.") : string.Join("\n", all.Take(4)),
            all.Count == 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);
    }

    /// <summary>Réenregistre les raccourcis (après ajout d'un instantané avec raccourci, par exemple).</summary>
    public void ReregisterHotkeys()
    {
        var problems = _hotkeys.RegisterAll(Config);
        if (problems.Count > 0) _tray.Balloon(L.T("Raccourcis"), string.Join("\n", problems.Take(4)), ToolTipIcon.Warning);
    }

    /// <summary>Ouvre l'éditeur pour l'écran sous le curseur.</summary>
    public void OpenEditor()
    {
        var hMon = Monitors.FromCursor();
        var ms = _engine.MonitorStates.FirstOrDefault(m => m.Info.Handle == hMon) ?? _engine.Primary;
        if (ms is not null) LayoutEditorForm.Open(this, ms);
    }

    void IAppHost.OpenEditor(MonitorState monitor, string? layoutId) => LayoutEditorForm.Open(this, monitor, layoutId);

    public void OpenPath(string path) => WindowOps.OpenWithShell(path);

    /// <summary>Crée (ou supprime, si déjà lancé en administrateur) la tâche de démarrage élevé, avec confirmation.</summary>
    public void ToggleElevatedTask(IWin32Window? owner)
    {
        if (WindowOps.IsProcessElevated() && AutoStart.IsElevatedTaskInstalled())
        {
            if (MessageBox.Show(owner, L.T("Supprimer le démarrage automatique en administrateur ?"), "SplitScreen", MessageBoxButtons.YesNo) == DialogResult.Yes)
                AutoStart.SetElevatedTask(false);
            _engine.RaiseStateChanged();
            return;
        }
        var answer = MessageBox.Show(owner,
            L.T("Windows empêche une application normale de déplacer les fenêtres lancées en administrateur.\n\nSplitScreen peut créer une tâche planifiée qui le lance en administrateur à chaque ouverture de session (une confirmation Windows va s'afficher). Relancez ensuite votre session ou démarrez la tâche.\n\nContinuer ?"),
            "SplitScreen", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes && AutoStart.SetElevatedTask(true))
            Balloon("SplitScreen", L.T("Tâche créée : SplitScreen démarrera en administrateur à la prochaine session."), ToolTipIcon.Info);
        _engine.RaiseStateChanged();
    }

    /// <summary>Quitte puis relance SplitScreen (nouvelle langue) ; la fenêtre principale se rouvre.</summary>
    public void Restart() { Program.RestartRequested = true; Exit(); }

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
            _platform.Dispose();
            _messages.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Fenêtre ordinaire redimensionnable, utilisée par le test de fumée (--test-window "titre").</summary>
internal static class TestWindow
{
    /// <param name="silent">Refuse toute activation : l'utilisateur garde le focus, même quand la fenêtre est agrandie.</param>
    public static int Run(string title, bool silent)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        using var f = new QuietForm { Text = title, StartPosition = FormStartPosition.Manual, Location = new Point(200, 200), Size = new Size(640, 420) };
        f.Controls.Add(new Label { Text = L.T("Fenêtre de test SplitScreen"), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter });
        if (silent) SetWindowsHookEx(5 /* WH_CBT */, RefuseActivation, 0, GetCurrentThreadId());
        Application.Run(f);
        return 0;
    }

    /// <summary>Ne prend pas le focus à l'ouverture.</summary>
    private sealed class QuietForm : Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    private delegate nint HookProc(int code, nint wParam, nint lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint SetWindowsHookEx(int id, HookProc proc, nint module, uint thread);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    private static readonly HookProc RefuseActivation = (code, _, _) => code == 5 /* HCBT_ACTIVATE */ ? 1 : 0;
}
