using System.IO.Pipes;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Sector.Core;
using Sector.Desktop.Gnome;
using Sector.Desktop.KWin;
using Sector.Desktop.UI;
using Sector.Desktop.X11;
using Sector.Engine;

namespace Sector.Desktop;

/// <summary>Arguments de lancement, les mêmes que sous Windows.</summary>
internal sealed record Options(string ConfigPath, bool CustomConfig, string LogDir, bool Verbose, bool Exit, bool Editor, bool Ui, bool Startup, string? TestWindow)
{
    public static Options Parse(string[] args)
    {
        string? config = null, logs = null, test = null;
        bool verbose = false, exit = false, editor = false, ui = false, startup = false;
        for (int i = 0; i < args.Length; i++)
            switch (args[i].ToLowerInvariant())
            {
                case "--config" when i + 1 < args.Length: config = args[++i]; break;
                case "--log-dir" when i + 1 < args.Length: logs = args[++i]; break;
                case "--test-window" when i + 1 < args.Length: test = args[++i]; break;
                case "--verbose": verbose = true; break;
                case "--exit": exit = true; break;
                case "--editor": editor = true; break;
                case "--ui": ui = true; break;
                case Core.Startup.Argument: startup = true; break;
            }
        return new(config ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Sector", "config.json"), config is not null,
            logs ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sector", "logs"),
            verbose, exit, editor, ui, startup, test);
    }
}

internal static class Program
{
    /// <summary>Relancer Sector après l'arrêt (changement de langue).</summary>
    internal static bool RestartRequested;

    private static int Main(string[] args)
    {
        var options = Options.Parse(args);
        if (options.Exit) return SingleInstance.Send("exit") ? 0 : 1;
        string? legacyConfigPath = options.CustomConfig || options.TestWindow is not null ? null
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SplitScreen", "config.json");
        bool migratedLegacy = legacyConfigPath is not null && ConfigStore.MigrateLegacyConfig(options.ConfigPath, legacyConfigPath);
        // Langue fixée avant tout texte affiché (y compris les noms des dispositions, lus au chargement de la configuration).
        L.Init(ConfigStore.PeekLanguage(options.ConfigPath));

        if (options.TestWindow is null && !SingleInstance.Acquire())
        {
            if (options.Startup) return 0; // déjà lancé : rien à montrer
            // Relancer l'application ouvre la fenêtre de l'instance existante (une configuration de test reste silencieuse).
            if (options.CustomConfig && !options.Ui && !options.Editor) return 2;
            return SingleInstance.Send(options.Editor ? "editor" : "open") ? 0 : 1;
        }
        if (options.TestWindow is null)
        {
            Log.Init(options.LogDir);
            Log.Verbose = options.Verbose;
            Log.Info($"Démarrage Sector {App.Version} ({RuntimeInformation.OSDescription}, config={options.ConfigPath})");
            if (migratedLegacy) Log.Info($"Réglages migrés depuis l'ancien dossier SplitScreen ({legacyConfigPath}).");
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Exception non gérée", e.ExceptionObject as Exception);
        }
        int code;
        try
        {
            code = AppBuilder.Configure(() => new App(options))
                .UsePlatformDetect()
                // Rendu logiciel : l'interface est statique et charger les pilotes OpenGL coûterait des dizaines de Mo.
                .With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software], WmClass = "sector" })
                .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
        }
        catch (Exception ex)
        {
            Log.Error("Arrêt anormal", ex);
            Console.Error.WriteLine("Sector : " + ex.Message);
            return 3;
        }
        Log.Info("Arrêt.");
        SingleInstance.Release();
        if (RestartRequested && Environment.ProcessPath is { } exe)
            System.Diagnostics.Process.Start(exe, options.CustomConfig ? ["--config", options.ConfigPath, "--ui"] : ["--ui"]);
        return code;
    }
}

/// <summary>Une instance par session graphique : fichier verrouillé, et socket pour les lancements suivants.</summary>
internal static class SingleInstance
{
    private static FileStream? _lock;

    private static string BasePath
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                Directory.CreateDirectory(dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sector"));
            var display = string.Concat((Environment.GetEnvironmentVariable("DISPLAY") ?? "").Where(char.IsAsciiLetterOrDigit));
            return Path.Combine(dir, $"sector-{display}");
        }
    }

    /// <summary>Faux si une autre instance tourne. Le verrou tombe avec le processus, même tué.</summary>
    public static bool Acquire()
    {
        try { _lock = new FileStream(BasePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); return true; }
        catch (IOException) { return false; }
    }

    public static void Release() => _lock?.Dispose();

    public static bool Send(string command)
    {
        try
        {
            if (!File.Exists(BasePath + ".sock")) return false;
            using var pipe = new NamedPipeClientStream(".", BasePath + ".sock", PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(2000);
            using var w = new StreamWriter(pipe);
            w.WriteLine(command);
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Reçoit les commandes des autres lancements, sur le thread de l'interface.</summary>
    public static async void Listen(Action<string> received)
    {
        while (true)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(BasePath + ".sock", PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var r = new StreamReader(pipe);
                using var timeout = new CancellationTokenSource(2000);
                if (await r.ReadLineAsync(timeout.Token) is { } line) received(line);
            }
            catch (OperationCanceledException) { } // connecté mais muet
            catch (Exception ex)
            {
                Log.Error("Écoute des autres lancements", ex);
                return;
            }
        }
    }
}

internal sealed class App(Options options) : Application
{
    public static string Version { get; } = typeof(App).Assembly.GetName().Version!.ToString(3);

    private DesktopHost? _host;

    public override void Initialize()
    {
        Name = "Sector";
        var theme = new FluentTheme();
        theme.Palettes[ThemeVariant.Dark] = new ColorPaletteResources
        {
            Accent = Color.Parse("#14B8A6"),
            RegionColor = Color.Parse("#111315"),
        };
        theme.Palettes[ThemeVariant.Light] = new ColorPaletteResources
        {
            Accent = Color.Parse("#0F766E"),
            RegionColor = Color.Parse("#F8FAFC"),
        };
        Styles.Add(theme);
        // SECTOR_THEME=light|dark (ou ancien SPLITSCREEN_THEME) : force un thème (captures de test).
        RequestedThemeVariant = (Environment.GetEnvironmentVariable("SECTOR_THEME") ?? Environment.GetEnvironmentVariable("SPLITSCREEN_THEME"))?.ToLowerInvariant() switch
        {
            "light" => ThemeVariant.Light, "dark" => ThemeVariant.Dark, _ => ThemeVariant.Default,
        };
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime) return;
        if (options.TestWindow is not null)
        {
            lifetime.ShutdownMode = ShutdownMode.OnLastWindowClose;
            new Window
            {
                Title = options.TestWindow, Width = 640, Height = 420, WindowStartupLocation = WindowStartupLocation.Manual, Position = new(200, 200),
                Content = Ui.Text(L.T("Fenêtre de test Sector")),
            }.Show();
            return;
        }
        Dispatcher.UIThread.UnhandledException += (_, e) => { Log.Error("Exception non gérée (UI)", e.Exception); e.Handled = true; };
        if (await Connect() is { } platform) _host = new DesktopHost(options, lifetime, platform);
        else lifetime.Shutdown(3);
    }

    /// <summary>Adaptateur du bureau en cours ; null s'il n'est pas pris en charge (l'utilisateur est prévenu).</summary>
    private static async Task<IDesktopPlatform?> Connect()
    {
        if (Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") != "wayland") return new X11Platform();
        string problem;
        var desktops = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Split(':');
        if (desktops.Contains("KDE"))
        {
            try { return await KWinPlatform.ConnectAsync(); }
            catch (InvalidOperationException ex) { Log.Error("Connexion à KWin", ex); }
            problem = L.T("KWin n'a pas répondu à Sector, qui demande KDE Plasma 6. Fermez puis rouvrez votre session, et réessayez.");
        }
        else if (desktops.Contains("GNOME"))
        {
            try { return await GnomePlatform.ConnectAsync(); } // null : l'utilisateur sait déjà pourquoi
            catch (InvalidOperationException ex) { Log.Error("Connexion à GNOME Shell", ex); }
            problem = L.T("GNOME Shell n'a pas répondu à Sector. Fermez puis rouvrez votre session, et réessayez.");
        }
        else
        {
            Log.Warn("Session Wayland sans KDE ni GNOME : non prise en charge.");
            problem = L.T("Sous Wayland, Sector gère KDE Plasma 6 et GNOME. Pour un autre bureau, ouvrez une session X11 (« Xorg »).");
        }
        await Ui.Info(null, "Sector", problem);
        return null;
    }
}
