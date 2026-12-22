using Sector.App.Native;
using Sector.App.UI;
using Sector.Core;
using Sector.Engine;

namespace Sector.App;

internal static class Program
{
    /// <summary>Relancer Sector après l'arrêt (changement de langue).</summary>
    internal static bool RestartRequested;

    /// <summary>Arguments à garder quand Sector se relance.</summary>
    internal static string[] Relaunch = [];

    [STAThread]
    private static int Main(string[] args)
    {
        bool guarded = !WindowOps.IsProcessElevated() || WindowOps.RefuseUntrustedJunctions(); // avant tout accès à un fichier
        string? configPath = null, logDir = null, testWindow = null, applyTo = null;
        bool verbose = false, noActivate = false, exit = false, editor = false, ui = false, startup = false;
        bool? updated = null;
        int waitFor = 0;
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
                case Startup.Argument: startup = true; break;
                case "--test-window" when i + 1 < args.Length: testWindow = args[++i]; break;
                // Mise à jour (voir Updater) : réservés à Sector lui-même.
                case "--apply-update" when i + 1 < args.Length: applyTo = args[++i]; break;
                case "--wait" when i + 1 < args.Length: int.TryParse(args[++i], out waitFor); break;
                case "--updated": updated = true; break;
                case "--update-failed": updated = false; break;
                case AutoStart.InstallArgument: return AutoStart.RegisterAsAdmin(); // réservé à Sector lui-même
                case "--no-activate": noActivate = true; break; // avec --test-window
            }
        }
        if (exit) return MessageWindow.PostExit() ? 0 : 1;
        if (testWindow is not null) return TestWindow.Run(testWindow, noActivate);
        bool customConfig = configPath is not null;
        Relaunch = [.. customConfig ? ["--config", Path.GetFullPath(configPath!)] : Array.Empty<string>(), .. logDir is not null ? ["--log-dir", Path.GetFullPath(logDir)] : Array.Empty<string>()];
        string? legacyConfigPath = customConfig ? null : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SplitScreen", "config.json");
        configPath ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Sector", "config.json");
        logDir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sector", "logs");
        if (applyTo is not null)
        {
            Log.Init(logDir);
            return Updater.Apply(applyTo, waitFor, Relaunch);
        }
        // Langue fixée avant tout texte affiché (y compris les noms des dispositions, lus au chargement de la config).
        string langHintPath = File.Exists(configPath) || legacyConfigPath is null ? configPath : legacyConfigPath;
        L.Init(ConfigStore.PeekLanguage(langHintPath));

        using var mutex = new Mutex(true, @"Local\Sector.Instance", out bool first);
        if (!first && editor) return MessageWindow.PostEditor() ? 0 : 1;
        if (!first)
        {
            if (startup) return 0; // déjà lancé : rien à montrer
            // Relancer l'exe ouvre la fenêtre de l'instance existante (une configuration de test reste silencieuse).
            if (customConfig && !ui) return 2;
            var open = MessageWindow.PostOpen();
            if (open == MessageWindow.OpenResult.Opened) return 0;
            MessageBox.Show(open == MessageWindow.OpenResult.Blocked
                    ? L.T("Sector est déjà lancé en administrateur : Windows l'empêche de répondre à ce lancement.\nDouble-cliquez sur son icône dans la zone de notification pour ouvrir sa fenêtre.")
                    : L.T("Sector est déjà lancé (icône dans la zone de notification)."),
                "Sector", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 2;
        }

        // Continuer remplacerait les réglages par ceux d'origine : le fichier paraîtrait absent.
        string? legacyToCheck = legacyConfigPath is not null && File.Exists(legacyConfigPath) ? legacyConfigPath : null;
        if ((WindowOps.IsBehindUntrustedJunction(configPath) ? configPath
                : legacyToCheck is not null && WindowOps.IsBehindUntrustedJunction(legacyToCheck) ? legacyToCheck
                : WindowOps.IsBehindUntrustedJunction(Path.Combine(logDir, "sector.log")) ? logDir : null) is { } refused)
        {
            MessageBox.Show(L.F("Sector est lancé en administrateur, mais ce chemin passe par une redirection de dossier créée sans droits d'administrateur :\n{0}\n\nPar sécurité, Sector ne la suit pas et s'arrête. Lancez-le sans droits d'administrateur, ou recréez la redirection depuis un terminal administrateur.", refused),
                "Sector", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 3;
        }
        bool migratedLegacy = legacyConfigPath is not null && ConfigStore.MigrateLegacyConfig(configPath, legacyConfigPath);

        Log.Init(logDir);
        Log.Verbose = verbose;
        Log.Info($"Démarrage Sector {Application.ProductVersion} (admin={WindowOps.IsProcessElevated()}, config={configPath})");
        if (migratedLegacy) Log.Info($"Réglages migrés depuis l'ancien dossier SplitScreen ({legacyConfigPath}).");
        if (!guarded) Log.Warn("Cette version de Windows ne permet pas de refuser les redirections de dossier.");
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // SECTOR_THEME=light|dark (ou ancien SPLITSCREEN_THEME) : force un thème (captures de test sans toucher au réglage de Windows).
        Application.SetColorMode((Environment.GetEnvironmentVariable("SECTOR_THEME") ?? Environment.GetEnvironmentVariable("SPLITSCREEN_THEME"))?.ToLowerInvariant() switch
        {
            "light" => SystemColorMode.Classic,
            "dark" => SystemColorMode.Dark,
            _ => SystemColorMode.System,
        });
        Application.ThreadException += (_, e) => Log.Error("Exception non gérée (UI)", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Exception non gérée", e.ExceptionObject as Exception);

        using var context = new SectorContext(configPath);
        if (editor) context.OpenEditor();
        if (Startup.OpensWindow(ui, startup, customConfig, editor, context.Config.StartMinimized)) context.OpenMainWindow(null);
        if (updated is { } ok) context.AfterUpdate(ok);
        Application.Run(context);
        Log.Info("Arrêt.");
        if (RestartRequested && Environment.ProcessPath is { } exe)
        {
            // Libérer l'instance unique avant de relancer, sinon la nouvelle instance se contenterait d'ouvrir celle-ci.
            mutex.ReleaseMutex();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, [.. Relaunch, "--ui"]) { UseShellExecute = false });
        }
        return 0;
    }
}

/// <summary>Assemble configuration, moteur, raccourcis et icône de notification.</summary>
internal sealed class SectorContext : ApplicationContext, IAppHost
{
    private readonly string _configPath;
    private readonly MessageWindow _messages = new();
    private readonly WindowsPlatform _platform;
    private readonly HotkeyManager _hotkeys;
    private readonly ZoneEngine _engine;
    private readonly TrayController _tray;
    private readonly AppCommands _commands;
    private readonly WallpaperService _wallpaper;
    private MainForm? _main;
    private readonly System.Windows.Forms.Timer _updateCheck = new() { Interval = 20_000 }; // une fois Windows démarré
    private bool _disposed;

    public AppConfig Config => _engine.Config;
    public string ConfigPath => _configPath;
    public ZoneEngine Engine => _engine;
    public HotkeyManager Hotkeys => _hotkeys;
    public AppCommands Commands => _commands;
    public WallpaperService Wallpaper => _wallpaper;
    public Icon AppIcon => _tray.AppIcon;

    public SectorContext(string configPath)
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
        _engine.Notify += msg => _tray.Balloon("Sector", msg, ToolTipIcon.Warning);
        _engine.Start();
        _wallpaper = new WallpaperService(_engine, _platform, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath))!, "wallpaper-state.json"),
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Log.Directory))!, "wallpaper"), SaveConfig);

        var problems = _hotkeys.RegisterAll(Config);
        if (problems.Count > 0) _tray.Balloon(L.T("Raccourcis"), string.Join("\n", problems.Take(4)), ToolTipIcon.Warning);
        else if (firstRun)
            _tray.Balloon(L.T("Sector est actif"),
                L.F("{0}+Espace : voir les zones · +PgSuiv : changer de disposition · clic droit sur l'icône : menu.", DefaultHotkeys.Mod),
                ToolTipIcon.Info);
        if (loaded.Warnings.Count > 0) _tray.Balloon(L.T("Configuration"), string.Join("\n", loaded.Warnings.Take(3)), ToolTipIcon.Warning);
        AutoStart.Refresh();
        _updateCheck.Tick += (_, _) => LookForUpdate();
        _updateCheck.Tick += (_, _) => CheckElevatedTask();
        _updateCheck.Start();
    }

    /// <summary>Si l'utilisateur l'a activé, cherche une nouvelle version et l'annonce.</summary>
    private async void LookForUpdate()
    {
        _updateCheck.Stop();
        var newer = await Updates.AtStartAsync(() => Config, SaveConfig, Updater.Current, DateOnly.FromDateTime(DateTime.Today));
        if (newer is null || _disposed) return;
        _engine.RaiseStateChanged();
        _tray.Balloon(L.F("Sector {0} est disponible.", newer), L.T("Cliquez ici pour l'installer depuis les options."), ToolTipIcon.Info, () => OpenMainWindow("options"));
    }

    /// <summary>Premier lancement après une mise à jour, réussie ou non.</summary>
    public void AfterUpdate(bool ok)
    {
        if (ok) _tray.Balloon("Sector", L.F("Sector {0} est installé.", Updater.Current), ToolTipIcon.Info);
        else _tray.Balloon("Sector", L.T("La nouvelle version n'a pas pu être installée. L'ancienne est toujours en place."), ToolTipIcon.Warning);
        Application.Idle += Answer; // la boucle des messages tourne : Sector répond
        void Answer(object? sender, EventArgs e)
        {
            Application.Idle -= Answer;
            if (ok) Updater.Started();
            Updater.CleanUp();
        }
    }

    private void OnHotkey(int id)
    {
        if (_hotkeys.ResolveWallpaper(id) is { } profile)
        {
            if (profile.Length == 0) _wallpaper.Step(1);
            else _commands.SelectWallpaperProfile(profile);
            return;
        }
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
            _tray?.Balloon("Sector", L.F("Impossible d'enregistrer la configuration : {0}", ex.Message), ToolTipIcon.Error);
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
        if (loaded.Error is not null)
        {
            _tray.Balloon(L.T("Configuration"), L.F("Configuration illisible, réglages en cours gardés : {0}", loaded.Error), ToolTipIcon.Warning);
            return;
        }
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
            if (MessageBox.Show(owner, L.T("Supprimer le démarrage automatique en administrateur ?"), "Sector", MessageBoxButtons.YesNo) == DialogResult.Yes)
                AutoStart.RemoveElevatedTask();
            _engine.RaiseStateChanged();
            return;
        }
        if (!AutoStart.IsExeProtected)
        {
            MessageBox.Show(owner,
                L.F("Pour démarrer en administrateur, Sector doit être dans un dossier protégé. Sinon, n'importe quel programme pourrait prendre sa place et obtenir les droits d'administrateur.\n\nQuittez Sector, déplacez Sector.exe dans « {0} », relancez-le, puis recommencez. Vos réglages sont conservés.",
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Sector")),
                "Sector", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var answer = MessageBox.Show(owner,
            L.T("Windows empêche une application normale de déplacer les fenêtres lancées en administrateur.\n\nSector peut créer une tâche planifiée qui le lance en administrateur à chaque ouverture de session (une confirmation Windows va s'afficher). Relancez ensuite votre session ou démarrez la tâche.\n\nContinuer ?"),
            "Sector", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes && AutoStart.InstallElevatedTask())
            Balloon("Sector", L.T("Tâche créée : Sector démarrera en administrateur à la prochaine session."), ToolTipIcon.Info);
        _engine.RaiseStateChanged();
    }

    /// <summary>Tâche créée par une version antérieure, qui acceptait tous les dossiers.</summary>
    private void CheckElevatedTask()
    {
        if (AutoStart.CheckElevatedTask())
            _tray.Balloon(L.T("Démarrage en administrateur"),
                L.F("Sector.exe est dans un dossier que tout programme peut modifier. Par sécurité, déplacez-le dans « {0} », puis activez de nouveau ce démarrage.",
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Sector")), ToolTipIcon.Warning);
    }

    /// <summary>Quitte puis relance Sector (nouvelle langue) ; la fenêtre principale se rouvre.</summary>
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
            _updateCheck.Dispose();
            _main?.Dispose();
            _hotkeys.Dispose();
            _wallpaper.Dispose();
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
        f.Controls.Add(new Label { Text = L.T("Fenêtre de test Sector"), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter });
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
