using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Sector.App.Native;
using Sector.Core;
using Sector.Engine;

namespace Sector.App;

/// <summary>Démarrage avec la session : clé Run (normal) ou tâche planifiée (administrateur, optionnelle).</summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Sector";
    private const string TaskName = "Sector (administrateur)";
    public const string InstallArgument = "--install-admin-task";

    private static string ExePath => Environment.ProcessPath ?? Application.ExecutablePath;

    public static bool IsEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(Name) is string s && s.Contains(ExePath, StringComparison.OrdinalIgnoreCase);
    }

    public static void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            k.DeleteValue("SplitScreen", throwOnMissingValue: false); // évite un double lancement après renommage
            k.SetValue(Name, $"\"{ExePath}\" {Startup.Argument}");
        }
        else k.DeleteValue(Name, throwOnMissingValue: false);
    }

    /// <summary>Inscription d'une version antérieure, sans argument : la fenêtre s'ouvrirait à chaque ouverture de session.</summary>
    public static void Refresh()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        if (k?.GetValue(Name) is string s && s.Equals($"\"{ExePath}\"", StringComparison.OrdinalIgnoreCase)) Set(true);
    }

    // ── Tâche planifiée ──
    // Par l'interface COM du Planificateur et non par schtasks.exe : la définition ne passe pas par un fichier, qu'un autre
    // programme pourrait remplacer avant sa lecture en administrateur.

    /// <summary>Faux si un programme sans droits peut remplacer Sector.exe (voir <see cref="AdminTask.IsProtected"/>).</summary>
    public static bool IsExeProtected => AdminTask.IsProtected(Path.GetFullPath(ExePath),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));

    private static dynamic TaskFolder()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("0F87369F-A4E5-4CFC-BD3E-73E6154572DD"), throwOnError: true)!)!;
        service.Connect();
        return service.GetFolder("\\");
    }

    public static bool IsElevatedTaskInstalled()
    {
        try { TaskFolder().GetTask(TaskName); return true; }
        catch (Exception e) when (e is IOException or COMException or UnauthorizedAccessException) { return false; } // absente, le plus souvent
    }

    /// <summary>Crée la tâche ; appelé en administrateur.</summary>
    private static void Register()
    {
        const int createOrUpdate = 6, interactiveToken = 3;
        using var id = WindowsIdentity.GetCurrent();
        TaskFolder().RegisterTask(TaskName, AdminTask.Xml(Path.GetFullPath(ExePath), id.Name), createOrUpdate, null, null, interactiveToken, null);
    }

    /// <summary>Lancé en administrateur par <see cref="InstallElevatedTask"/> (--install-admin-task).</summary>
    /// <returns>Code de sortie : 0, ou le code de l'erreur.</returns>
    public static int RegisterAsAdmin()
    {
        const int accessDenied = 5;
        if (!IsExeProtected || !WindowOps.IsProcessElevated()) return accessDenied;
        try { Register(); return 0; }
        catch (Exception e) { return e.HResult; }
    }

    /// <summary>Crée la tâche « à l'ouverture de session, en administrateur » ; demande la confirmation de Windows si besoin.</summary>
    public static bool InstallElevatedTask()
    {
        try
        {
            int code;
            if (WindowOps.IsProcessElevated()) code = RegisterAsAdmin();
            else
            {
                using var p = Process.Start(new ProcessStartInfo(ExePath, InstallArgument) { UseShellExecute = true, Verb = "runas" })!;
                code = p.WaitForExit(15000) ? p.ExitCode : -1;
            }
            Log.Info($"Tâche planifiée administrateur : {(code == 0 ? "créée" : $"échec 0x{code:X8}")}");
            if (code == 0) Set(false); // éviter deux lancements
            return code == 0;
        }
        catch (Win32Exception e) { Log.Warn($"Tâche planifiée administrateur : {e.Message}"); return false; } // confirmation refusée
    }

    /// <summary>Supprime la tâche ; Sector doit être lancé en administrateur.</summary>
    public static void RemoveElevatedTask()
    {
        try { TaskFolder().DeleteTask(TaskName, 0); Log.Info("Tâche planifiée administrateur supprimée."); }
        catch (Exception e) when (e is IOException or COMException or UnauthorizedAccessException) { Log.Warn($"Tâche planifiée administrateur : {e.Message}"); }
    }

    /// <summary>
    /// Tâche créée par une version antérieure : lui donne les réglages actuels (batterie, durée, argument de démarrage).
    /// </summary>
    /// <returns>Vrai si elle lance un exécutable que n'importe quel programme peut remplacer.</returns>
    public static bool CheckElevatedTask()
    {
        if (!WindowOps.IsProcessElevated()) return false;
        try
        {
            dynamic task = TaskFolder().GetTask(TaskName).Definition;
            string exe = task.Actions.Item(1).Path;
            string? arguments = task.Actions.Item(1).Arguments;
            if (!exe.Trim('"').Equals(Path.GetFullPath(ExePath), StringComparison.OrdinalIgnoreCase)) return false;
            if (task.Settings.StopIfGoingOnBatteries || string.IsNullOrEmpty(arguments)) { Register(); Log.Info("Tâche planifiée administrateur mise à jour."); }
            return !IsExeProtected;
        }
        catch (Exception e) when (e is IOException or COMException or UnauthorizedAccessException) { return false; } // pas de tâche
    }
}
