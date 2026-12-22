using System.Text.Json;
using SplitScreen.Core;

namespace SplitScreen.Engine;

/// <summary>
/// Fond d'écran du système. <see cref="Images"/> : écran → fichier, vide si aucun. Les autres champs, propres à la plateforme,
/// ne servent qu'à le rétablir.
/// </summary>
internal sealed record DesktopBackground(Dictionary<string, string> Images, int Position = 0, int Color = 0)
{
    /// <summary>Dossiers ou images du diaporama du système ; vide s'il est inactif.</summary>
    public string[] Slideshow { get; init; } = [];
    public int SlideshowOptions { get; init; }
    public uint SlideshowTick { get; init; }
    public WallpaperFit Fit { get; init; }
    /// <summary>Une seule image étendue sur tous les écrans.</summary>
    public bool Span { get; init; }
    /// <summary>Le système choisit lui-même les images : seule l'image actuelle pourra être rétablie.</summary>
    public bool Managed { get; init; }
}

/// <summary>
/// Applique la clé « wallpaper » de la configuration. Suit <see cref="ZoneEngine.StateChanged"/> : réglage, écrans et
/// configuration rechargée passent par là. Décide sur le thread du moteur, compose et parle au système en arrière-plan.
/// </summary>
internal sealed class WallpaperService : IDisposable
{
    private const string Off = "";

    private sealed record Shown(string File, string Key);

    /// <summary>Mémoire entre deux lancements (wallpaper-state.json).</summary>
    private sealed class State
    {
        /// <summary>Fond d'avant l'activation, à rétablir ; null si SplitScreen n'a rien changé.</summary>
        public DesktopBackground? Original { get; set; }
        public Dictionary<string, Shown> Shown { get; set; } = new();
        /// <summary>Le fond a été changé hors de SplitScreen, qui n'y touche plus.</summary>
        public bool Released { get; set; }
    }

    private readonly ZoneEngine _engine;
    private readonly IPlatform _platform;
    private readonly string _statePath, _folder;
    private readonly Action _saveConfig;
    private readonly IEngineTimer _timer;
    private State _state = new();
    private string _wanted = Off, _settings = Off;
    private CancellationTokenSource? _work;
    private bool _disposed;

    /// <summary>Exécution en arrière-plan ; remplacée par une exécution immédiate dans les tests.</summary>
    internal Func<Action, Task> Run { get; init; } = Task.Run;

    /// <summary>Écrans dont le fond n'a pas pu être composé → raison.</summary>
    public IReadOnlyDictionary<string, string> Problems { get; private set; } = new Dictionary<string, string>();
    public bool Released => _state.Released;
    public bool Locked => _platform.BackgroundLocked;

    /// <param name="folder">Dossier des images composées ; SplitScreen n'y efface que ses propres fichiers.</param>
    public WallpaperService(ZoneEngine engine, IPlatform platform, string statePath, string folder, Action saveConfig)
    {
        _engine = engine;
        _platform = platform;
        _statePath = statePath;
        _folder = folder;
        _saveConfig = saveConfig;
        _timer = platform.CreateTimer(500, OnTimer);
        try { if (File.Exists(statePath)) _state = JsonSerializer.Deserialize<State>(File.ReadAllText(statePath)) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Log.Warn("État des fonds d'écran : " + ex.Message); }
        _settings = Settings();
        _wanted = _state.Original is null ? Off : "?";
        engine.StateChanged += OnStateChanged;
        platform.BackgroundChanged += OnBackgroundChanged;
        OnStateChanged();
    }

    private WallpaperConfig Config => _engine.Config.Wallpaper;

    private string Settings() => Config.Enabled ? JsonSerializer.Serialize(Config.Active()) : Off;

    private List<WallpaperScreen> Screens() => _engine.MonitorStates.OrderByDescending(m => m.Info.IsPrimary)
        .Select(m => new WallpaperScreen(m.Id, m.Info.Bounds, m.Info.Dpi, m.Info.MmWidth, m.Info.MmHeight)).ToList();

    private void OnStateChanged()
    {
        var want = Config.Enabled ? Settings() + string.Join('|', Screens()) : Off;
        if (want == _wanted) return;
        _wanted = want;
        _work?.Cancel();
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>Reprend la main après un changement fait hors de SplitScreen.</summary>
    public void TakeBack()
    {
        _state.Released = false;
        _state.Shown.Clear();
        _wanted = "?";
        OnStateChanged();
    }

    /// <summary>Lit le fond actuel, sans rien modifier.</summary>
    public async Task<DesktopBackground> ReadAsync()
    {
        DesktopBackground? now = null;
        await Run(() => now = _platform.ReadBackground());
        return now!;
    }

    /// <summary>Un fond différent de celui posé par SplitScreen, sur un écran où il en avait posé un.</summary>
    private bool ChangedOutside(DesktopBackground now, IReadOnlyDictionary<string, Shown> shown) =>
        now.Images.Any(i => shown.ContainsKey(i.Key) && !i.Value.StartsWith(_folder, StringComparison.OrdinalIgnoreCase));

    private async void OnBackgroundChanged()
    {
        if (!Config.Enabled || _work is not null || _state.Released || _state.Shown.Count == 0) return;
        try
        {
            var now = await ReadAsync();
            if (_work is not null || _disposed || !ChangedOutside(now, _state.Shown)) return;
            Release();
        }
        catch (Exception ex) { Log.Error("Lecture du fond d'écran", ex); }
    }

    private void Release()
    {
        Log.Info("Fond d'écran changé hors de SplitScreen : il n'y touche plus.");
        _state.Released = true;
        SaveState();
        _engine.RaiseStateChanged();
    }

    private async void OnTimer()
    {
        if (_work is not null) return; // annulée : le minuteur repassera
        _timer.Stop();
        using var work = _work = new CancellationTokenSource();
        try
        {
            if (Config.Enabled) await Apply(work.Token);
            else if (_state.Original is { } original) await Restore(original);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("Fond d'écran", ex);
            Problems = new Dictionary<string, string> { [""] = ex.Message };
        }
        finally { _work = null; }
        if (!_disposed) _engine.RaiseStateChanged();
    }

    private async Task Apply(CancellationToken stop)
    {
        if (_platform.BackgroundLocked) return;
        bool byUser = Settings() != _settings;
        if (_state.Released && !byUser) return;

        var now = await ReadAsync();
        stop.ThrowIfCancellationRequested();
        if (!byUser && ChangedOutside(now, _state.Shown)) { Release(); return; }
        var screens = Screens();
        if (_state.Original is null)
        {
            DesktopBackground original = now;
            await Run(() => original = Keep(now));
            _state.Original = original;
            SaveState(); // avant toute modification
        }
        if (Config.Active() is not { Surfaces.Count: > 0 })
        {
            var profile = WallpaperLogic.FromCurrent(screens.Select(s => (s.Id, now.Images.GetValueOrDefault(s.Id, ""))).ToList(), now.Fit, now.Span, now.Color);
            Config.Profiles.RemoveAll(p => p.Surfaces.Count == 0);
            Config.Profiles.Add(profile);
            Config.ActiveProfile = profile.Name;
            _saveConfig();
            _wanted = Settings() + string.Join('|', screens);
        }
        var settings = Settings();
        var plans = WallpaperLogic.Plan(Config.Active()!, screens);
        var before = new Dictionary<string, Shown>(_state.Shown);
        var shown = new Dictionary<string, Shown>();
        IReadOnlyDictionary<string, string> problems = new Dictionary<string, string>();
        await Run(() =>
        {
            Directory.CreateDirectory(_folder);
            var todo = new List<(WallpaperPlan Plan, string File)>();
            var keys = new Dictionary<string, string>();
            foreach (var p in plans)
            {
                var key = JsonSerializer.Serialize(p) + (p.Surface.Source == WallpaperSource.Image ? File.GetLastWriteTimeUtc(p.Surface.File).Ticks : 0);
                keys[p.MonitorId] = key;
                if (before.TryGetValue(p.MonitorId, out var old) && old.Key == key && File.Exists(old.File) && now.Images.GetValueOrDefault(p.MonitorId) == old.File)
                    shown[p.MonitorId] = old;
                else todo.Add((p, Path.Combine(_folder, $"{Guid.NewGuid():N}.png")));
            }
            problems = _platform.ComposeBackground(todo, stop);
            stop.ThrowIfCancellationRequested();
            var ready = todo.Where(t => !problems.ContainsKey(t.Plan.MonitorId)).ToDictionary(t => t.Plan.MonitorId, t => t.File);
            if (ready.Count > 0) _platform.SetBackground(ready);
            foreach (var (id, file) in ready) shown[id] = new(file, keys[id]);
            foreach (var id in problems.Keys) if (before.TryGetValue(id, out var old)) shown[id] = old; // le fond actuel reste
        });
        foreach (var (id, reason) in problems)
            if (Problems.GetValueOrDefault(id) != reason) Log.Warn($"Fond d'écran de {id} : {reason}");
        Problems = problems;
        _settings = settings;
        _state.Released = false;
        _state.Shown = shown;
        SaveState();
        await Run(() => Clean(shown.Values.Select(s => s.File)));
        Log.Info($"Fond d'écran : {shown.Count} écran(s) à jour.");
    }

    /// <summary>
    /// Remet le fond d'avant l'activation, sauf si l'utilisateur en a choisi un autre entre-temps dans les réglages du système.
    /// </summary>
    private async Task Restore(DesktopBackground original)
    {
        bool released = _state.Released;
        var shown = _state.Shown;
        IEnumerable<string> used = [];
        await Run(() =>
        {
            var now = _platform.ReadBackground();
            used = now.Images.Values;
            if (released || ChangedOutside(now, shown)) return;
            var back = original with
            {
                Images = original.Images.ToDictionary(i => i.Key, i => !File.Exists(i.Value) && File.Exists(Backup(i.Value)) ? Backup(i.Value) : i.Value),
            };
            _platform.RestoreBackground(back);
            used = back.Images.Values; // et non relu : Windows répond encore l'ancien fond, et l'image rétablie serait effacée
        });
        _state = new();
        _settings = Off;
        Problems = new Dictionary<string, string>();
        File.Delete(_statePath);
        // Les copies de secours restent si le système les affiche : l'image d'origine avait disparu.
        await Run(() => Clean(used));
        Log.Info("Fond d'écran d'origine rétabli.");
    }

    /// <summary>Copie les images d'origine : le système ou l'utilisateur peut les effacer avant le rétablissement.</summary>
    private DesktopBackground Keep(DesktopBackground now)
    {
        Directory.CreateDirectory(_folder);
        foreach (var file in now.Images.Values.Where(File.Exists).Distinct())
            try { File.Copy(file, Backup(file), overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Copie du fond d'origine : " + ex.Message); }
        return now;
    }

    private string Backup(string file) =>
        Path.Combine(_folder, "origine-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(file)))[..16] + Path.GetExtension(file));

    /// <summary>Supprime les images composées et les copies qui ne servent plus.</summary>
    private void Clean(IEnumerable<string> used)
    {
        if (!Directory.Exists(_folder)) return;
        var keep = used.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(_folder))
        {
            var name = Path.GetFileNameWithoutExtension(f);
            bool ours = Guid.TryParseExact(name, "N", out _) || (_state.Original is null && name.StartsWith("origine-", StringComparison.Ordinal));
            if (!ours || keep.Contains(f)) continue;
            try { File.Delete(f); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Debug("Fond d'écran gardé : " + ex.Message); }
        }
    }

    private void SaveState()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_statePath))!);
        File.WriteAllText(_statePath + ".tmp", JsonSerializer.Serialize(_state));
        File.Move(_statePath + ".tmp", _statePath, overwrite: true);
    }

    public void Dispose()
    {
        _disposed = true;
        _engine.StateChanged -= OnStateChanged;
        _platform.BackgroundChanged -= OnBackgroundChanged;
        _work?.Cancel();
        _timer.Dispose();
    }
}
