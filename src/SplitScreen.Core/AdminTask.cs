using System.Security;

namespace SplitScreen.Core;

/// <summary>Tâche planifiée qui lance SplitScreen en administrateur à l'ouverture de session.</summary>
public static class AdminTask
{
    /// <summary>
    /// Vrai si seul un administrateur peut remplacer l'exécutable. Ailleurs, n'importe quel programme prendrait sa place et serait
    /// lancé en administrateur, sans confirmation.
    /// </summary>
    /// <param name="exe">Chemin complet, sans « .. ».</param>
    // ponytail: dossiers « Program Files » seulement ; lire les droits (ACL) de toute l'arborescence si un autre dossier doit convenir.
    public static bool IsProtected(string exe, params string[] protectedFolders) =>
        protectedFolders.Any(f => f.Length > 0 && exe.StartsWith(f.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Définition de la tâche. Les réglages par défaut de Windows ne conviennent pas : pas de démarrage sur batterie, arrêt au
    /// débranchement, arrêt après 72 h, priorité inférieure à la normale.
    /// </summary>
    public static string Xml(string exe, string user) => $"""
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers><LogonTrigger><UserId>{SecurityElement.Escape(user)}</UserId></LogonTrigger></Triggers>
          <Principals><Principal id="Author"><UserId>{SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>5</Priority>
          </Settings>
          <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>{Startup.Argument}</Arguments></Exec></Actions>
        </Task>
        """;
}
