namespace SplitScreen.Engine;

/// <summary>Ce que les commandes partagées demandent à l'application : ses fenêtres et son cycle de vie.</summary>
internal interface IAppHost
{
    string ConfigPath { get; }
    void SaveConfig();
    /// <summary>Relit config.json et réapplique tout.</summary>
    void ReloadConfig();
    void OpenMainWindow(string? page);
    void OpenEditor(MonitorState monitor, string? layoutId);
    /// <summary>Ouvre un fichier ou un dossier avec le système.</summary>
    void OpenPath(string path);
    void Exit();
    void Restart();
}
