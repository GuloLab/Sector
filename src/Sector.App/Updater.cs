using System.ComponentModel;
using System.Diagnostics;
using Sector.Core;
using Sector.Engine;

namespace Sector.App;

/// <summary>
/// Met Sector à jour sur place. La nouvelle version est lancée depuis « Sector.update.exe » : elle prouve ainsi
/// qu'elle démarre, attend la fin de l'ancienne, prend sa place, puis la remet si la fenêtre ne s'ouvre pas. Une application
/// ne peut pas se remplacer elle-même : .NET lit encore son exécutable après le démarrage.
/// </summary>
internal static class Updater
{
    private const string ReadyName = @"Local\Sector.UpdateReady", StartedName = @"Local\Sector.UpdateStarted";
    private const string FormerReadyName = @"Local\SplitScreen.UpdateReady"; // attendu par les versions 1.5.0 à 1.7.0
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60); // l'antivirus peut retenir un premier lancement

    public static string Current { get; } = Application.ProductVersion.Split('+')[0];
    private static string Exe { get; } = Environment.ProcessPath!;

    /// <summary>Version trouvée plus tôt et pas encore installée.</summary>
    public static string? Waiting(AppConfig config) => Updates.IsNewer(config.UpdateFound, Current) ? config.UpdateFound : null;

    /// <summary>Faux pour une compilation de développement (plusieurs fichiers) et dans un dossier protégé.</summary>
    public static bool CanReplace()
    {
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "Sector.dll"))) return false;
        try
        {
            using var probe = new FileStream(Path.Combine(Path.GetDirectoryName(Exe)!, Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Télécharge et lance la nouvelle version, qui attend alors la fermeture de Sector.</summary>
    /// <param name="relaunch">Arguments à garder au relancement.</param>
    /// <param name="ready">Appelée une fois le fichier contrôlé : il n'est plus temps d'annuler.</param>
    /// <exception cref="UpdateException" />
    /// <exception cref="OperationCanceledException" />
    public static async Task PrepareAsync(string version, IEnumerable<string> relaunch, Action<int> percent, Action ready, CancellationToken cancel)
    {
        bool done = false, placed = false;
        try
        {
            using var zip = await Updates.DownloadAsync(version, percent, cancel);
            ready();
            Log.Info($"Mise à jour : {Current} vers {version}");
            await Task.Run(() =>
            {
                placed = true;
                using var file = ExeSwap.Extract(zip, Exe);
                using var signal = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyName);
                using var next = Start(file.Name, ["--apply-update", Exe, "--wait", Environment.ProcessId.ToString(), .. relaunch]);
                done = Wait(signal, next);
            }, CancellationToken.None);
            if (!done) throw new UpdateException(L.T("La nouvelle version n'a pas démarré. Rien n'a été changé."));
        }
        catch (Win32Exception e) { throw new UpdateException(L.T("La nouvelle version n'a pas démarré. Rien n'a été changé."), e); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(L.T("Le fichier n'a pas pu être enregistré. Vérifiez la place libre sur le disque. Rien n'a été installé."), e);
        }
        finally
        {
            if (placed && !done)
                try { File.Delete(ExeSwap.NextOf(Exe)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // réécrit à l'essai suivant
        }
    }

    /// <summary>Lancé depuis « Sector.update.exe » (--apply-update).</summary>
    public static int Apply(string exe, int pid, string[] relaunch)
    {
        Process old;
        try { old = Process.GetProcessById(pid); }
        catch (ArgumentException) { return 1; }
        using (old)
        {
            _ = old.Handle; // ouvert avant le signal : ce numéro pourrait ensuite servir à un autre programme
            Signal(ReadyName);
            Signal(FormerReadyName);
            if (!old.WaitForExit(Patience)) { Log.Warn("Mise à jour : Sector ne s'est pas fermé."); return 1; }
        }
        if (!Retry(() => ExeSwap.Apply(exe))) { Start(exe, ["--update-failed", "--ui", .. relaunch]).Dispose(); return 1; }
        using var started = new EventWaitHandle(false, EventResetMode.ManualReset, StartedName);
        Process? app = null;
        try
        {
            app = Start(exe, ["--updated", "--ui", .. relaunch]);
            if (Wait(started, app)) return 0;
        }
        catch (Win32Exception e) { Log.Error("Mise à jour : lancement", e); }
        finally { app?.Dispose(); }
        Log.Warn("Mise à jour : la nouvelle version n'a pas démarré, retour à l'ancienne.");
        if (Retry(() => ExeSwap.Undo(exe))) Start(exe, ["--update-failed", "--ui", .. relaunch]).Dispose();
        return 1;
    }

    /// <summary>La nouvelle version répond : celle qui a fait l'échange peut s'arrêter.</summary>
    public static void Started() => Signal(StartedName);

    /// <summary>Efface les fichiers de l'échange, si besoin une fois le programme qui l'a fait arrêté.</summary>
    public static void CleanUp() => Task.Run(() =>
    {
        for (int i = 0; !ExeSwap.CleanUp(Exe); i++)
        {
            if (i == 60) { Log.Warn("Mise à jour : des fichiers de l'échange restent à côté de Sector.exe."); return; }
            Thread.Sleep(500);
        }
    });

    private static void Signal(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var signal)) return;
        signal.Set();
        signal.Dispose();
    }

    /// <returns>Faux si le programme s'arrête, ou ne répond pas à temps : il est alors arrêté.</returns>
    private static bool Wait(EventWaitHandle signal, Process program)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < Patience)
        {
            if (signal.WaitOne(200)) return true;
            if (program.HasExited) return signal.WaitOne(0);
        }
        try { program.Kill(); program.WaitForExit(5000); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
        return false;
    }

    /// <summary>Un antivirus peut tenir le fichier un instant.</summary>
    private static bool Retry(Action action)
    {
        for (int i = 0; ; i++)
            try { action(); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (i == 20) { Log.Error("Mise à jour : échange des fichiers", e); return false; }
                Thread.Sleep(500);
            }
    }

    private static Process Start(string exe, IEnumerable<string> args) =>
        Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Exe)! })!;
}
