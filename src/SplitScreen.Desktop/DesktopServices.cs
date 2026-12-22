using Avalonia.Threading;
using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.Desktop;

/// <summary>Ce que l'application attend de son adaptateur, en plus du moteur.</summary>
internal interface IDesktopPlatform : IPlatform
{
    /// <summary>Dernière fenêtre active d'une autre application : ouvrir le menu de l'icône peut prendre le focus.</summary>
    nint LastActive { get; }
}

/// <summary>Services communs aux bureaux Linux, quel que soit le gestionnaire de fenêtres.</summary>
internal static class DesktopServices
{
    /// <summary>Exécutable d'un processus ; null s'il est illisible (Flatpak, autre utilisateur).</summary>
    public static string? ProcessName(int pid)
    {
        try
        {
            if (pid > 0 && File.ResolveLinkTarget($"/proc/{pid}/exe", false) is { } exe)
                return exe.Name.Replace(" (deleted)", ""); // application mise à jour pendant qu'elle tourne
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static string AutoStartPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "autostart", "splitscreen.desktop");

    public static bool AutoStart
    {
        get => File.Exists(AutoStartPath);
        set
        {
            if (!value) { File.Delete(AutoStartPath); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(AutoStartPath)!);
            File.WriteAllText(AutoStartPath, AutoStartEntry(" " + Startup.Argument));
        }
    }

    private static string AutoStartEntry(string arguments)
    {
        // Chemin protégé selon la norme « Desktop Entry » (guillemets, puis échappement général).
        string exe = string.Concat(Environment.ProcessPath!.Select(ch => ch switch
        {
            '"' or '`' or '$' => @"\\" + ch, '\\' => @"\\\\", '%' => "%%", _ => ch.ToString(),
        }));
        return $"[Desktop Entry]\nType=Application\nName=SplitScreen\nExec=\"{exe}\"{arguments}\nTerminal=false\n";
    }

    /// <summary>Fichier d'une version antérieure, sans argument : la fenêtre s'ouvrirait à chaque ouverture de session.</summary>
    public static void RefreshAutoStart()
    {
        try { if (AutoStart && File.ReadAllText(AutoStartPath) == AutoStartEntry("")) AutoStart = true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Démarrage automatique : " + ex.Message); }
    }
}

internal sealed class UiTimer : IEngineTimer
{
    private readonly DispatcherTimer _timer;

    public UiTimer(int intervalMs, Action tick)
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(intervalMs) };
        _timer.Tick += (_, _) => tick();
    }

    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();
    public void Dispose() => _timer.Stop();
}
