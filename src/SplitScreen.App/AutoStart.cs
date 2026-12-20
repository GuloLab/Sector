using System.Diagnostics;
using Microsoft.Win32;
using SplitScreen.Engine;

namespace SplitScreen.App;

/// <summary>Démarrage avec la session : clé Run (normal) ou tâche planifiée (administrateur, optionnelle).</summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "SplitScreen";
    private const string TaskName = "SplitScreen (administrateur)";

    private static string ExePath => Environment.ProcessPath ?? Application.ExecutablePath;

    public static bool IsEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(Name) is string s && s.Contains(ExePath, StringComparison.OrdinalIgnoreCase);
    }

    public static void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue(Name, $"\"{ExePath}\"");
        else k.DeleteValue(Name, throwOnMissingValue: false);
    }

    public static bool IsElevatedTaskInstalled()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{TaskName}\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            p!.WaitForExit(5000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>Crée ou supprime la tâche planifiée « au démarrage de session, privilèges élevés » (demande UAC).</summary>
    public static bool SetElevatedTask(bool install)
    {
        string args = install
            ? $"/Create /F /TN \"{TaskName}\" /SC ONLOGON /RL HIGHEST /TR \"\\\"{ExePath}\\\"\""
            : $"/Delete /F /TN \"{TaskName}\"";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            p!.WaitForExit(15000);
            bool ok = p.ExitCode == 0;
            Log.Info($"Tâche planifiée administrateur {(install ? "créée" : "supprimée")} : {(ok ? "OK" : "échec " + p.ExitCode)}");
            if (ok && install) Set(false); // éviter deux lancements
            return ok;
        }
        catch (Exception ex)
        {
            Log.Warn($"Tâche planifiée administrateur : {ex.Message}");
            return false;
        }
    }
}
