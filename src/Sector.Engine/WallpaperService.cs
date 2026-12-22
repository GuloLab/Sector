using System.Text.Json;
using Sector.Core;

namespace Sector.Engine;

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
/// configuration rechargée passent par là. Fait défiler les diaporamas et choisit le profil selon les déclencheurs. Décide
/// sur le thread du moteur, compose et parle au système en arrière-plan.
/// </summary>
internal sealed class WallpaperService : IDisposable
{
    private const string Off = "";

    private sealed record Shown(string File, string Key);

    /// <summary>Image choisie par un diaporama pour un emplacement.</summary>
    private sealed record Current(string File, DateTimeOffset Since);

    /// <summary>Dernière image reçue d'une source en ligne, et jour de la dernière réponse. <c>Problem</c> : ce jour-là a échoué.</summary>
    private sealed record Online(string File, DateOnly Day, string Title, string Credit, string Problem);

    /// <summary>Mémoire entre deux lancements (wallpaper-state.json).</summary>
    private sealed class State
    {
        /// <summary>Fond d'avant l'activation, à rétablir ; null si Sector n'a rien changé.</summary>
        public DesktopBackground? Original { get; set; }
        public Dictionary<string, Shown> Shown { get; set; } = new();
        /// <summary>Le fond a été changé hors de Sector, qui n'y touche plus.</summary>
        public bool Released { get; set; }
        /// <summary>« profil↵emplacement » → image du diaporama.</summary>
        public Dictionary<string, Current> Slots { get; set; } = new();
        /// <summary>« profil↵écrans↵orientation » → avancement du diaporama.</summary>
        public Dictionary<string, WallpaperCursor> Cursors { get; set; } = new();
        public bool Paused { get; set; }
        /// <summary>Dernier espace de travail restauré.</summary>
        public string? Workspace { get; set; }
        /// <summary>État du PC à la dernière évaluation des déclencheurs.</summary>
        public string? Moment { get; set; }
        /// <summary>Source en ligne → image. Remplacé et jamais modifié : lu aussi en arrière-plan.</summary>
        public Dictionary<string, Online> Online { get; set; } = new();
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

    private IEngineTimer? _due; // armé sur la prochaine échéance, absent si rien n'est à faire
    private DateTimeOffset _lastTry, _notBefore;
    private int _step;
    private bool _starting = true;
    private string? _rules;

    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, DateTimeOffset> _retry = new(); // sources en ligne restées sans réponse
    private string? _fetching;

    // Utilisés seulement par le travail en arrière-plan, un à la fois.
    private readonly Dictionary<string, (List<string> Files, int At)> _history = new();
    private readonly Dictionary<string, (int, int)> _sizes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _bad = new(StringComparer.OrdinalIgnoreCase), _told = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Exécution en arrière-plan ; remplacée par une exécution immédiate dans les tests.</summary>
    internal Func<Action, Task> Run { get; init; } = Task.Run;
    internal Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;
    internal TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;
    /// <summary>Dossier d'un diaporama qui n'en cite aucun.</summary>
    internal string Pictures { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

    /// <summary>Télécharge une image en ligne ; remplacée dans les tests.</summary>
    internal Func<string, CancellationToken, Task<OnlineImage>> Download { get; init; } = (key, stop) => WallpaperOnline.GetAsync(key, stop);
    private string OnlineFolder => Path.Combine(_folder, "en-ligne");

    /// <summary>Écrans dont le fond n'a pas pu être composé → raison.</summary>
    public IReadOnlyDictionary<string, string> Problems { get; private set; } = new Dictionary<string, string>();
    public bool Released => _state.Released;
    public bool Locked => _platform.BackgroundLocked;
    /// <summary>Diaporamas arrêtés par l'utilisateur.</summary>
    public bool Paused => _state.Paused;

    /// <param name="folder">Dossier des images composées ; Sector n'y efface que ses propres fichiers.</param>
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
        platform.ConditionsChanged += OnConditionsChanged;
        engine.SnapshotRestored += OnSnapshotRestored;
        OnStateChanged();
    }

    private WallpaperConfig Config => _engine.Config.Wallpaper;

    private string Settings() => Config.Enabled ? JsonSerializer.Serialize(Config.Active()) : Off;

    /// <summary>Écrans présents, le principal en premier ; leurs zones seulement si une surface s'en sert.</summary>
    public List<WallpaperScreen> Screens()
    {
        bool zones = Config.Active()?.Surfaces.Any(s => s.PerZone) == true;
        return _engine.MonitorStates.OrderByDescending(m => m.Info.IsPrimary)
            .Select(m => new WallpaperScreen(m.Id, m.Info.Bounds, m.Info.Dpi, m.Info.MmWidth, m.Info.MmHeight, zones ? m.Zones : null)).ToList();
    }

    private string Wanted() => Config.Enabled ? Settings() + JsonSerializer.Serialize(Screens()) + string.Join('|', Config.Excluded) : Off;

    private void OnStateChanged()
    {
        Follow();
        var want = Wanted();
        if (want == _wanted) return;
        _wanted = want;
        _work?.Cancel();
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>Reprend la main après un changement fait hors de Sector.</summary>
    public void TakeBack()
    {
        _state.Released = false;
        _state.Shown.Clear();
        _wanted = "?";
        OnStateChanged();
    }

    // ── Diaporama ──

    private static string Key(string profile, string slot) => profile + "\n" + slot;

    private static bool Is(Current? c, WallpaperSurface s, string pictures) => c is not null && WallpaperShow.Belongs(s, c.File, pictures);

    /// <summary>Image d'un emplacement ; null si le diaporama n'en a pas encore choisi.</summary>
    public string? FileOf(WallpaperSurface surface, WallpaperSlot slot) =>
        WallpaperOnline.IsOnline(surface) ? OnlineFile(surface)
        : !WallpaperLogic.Rotates(surface, slot) ? WallpaperLogic.Fixed(surface, slot)
        : _state.Slots.GetValueOrDefault(Key(Config.Active()?.Name ?? "", slot.Id)) is { } c && Is(c, surface, Pictures) ? c.File : null;

    /// <summary>Images affichées, écran par écran. <c>Rotates</c> : elle vient d'un diaporama.</summary>
    public IReadOnlyList<(string MonitorId, string File, bool Rotates)> Images()
    {
        if (!Config.Enabled || Config.Active() is not { } profile) return [];
        return Screens().SelectMany(s => WallpaperLogic.Slots(profile, [s]).Select(x => (s.Id, File: FileOf(x.Surface, x.Slot) ?? "", Rotates: WallpaperLogic.Rotates(x.Surface, x.Slot))))
            .Where(x => x.File.Length > 0).Distinct().ToList();
    }

    /// <summary>Un diaporama est-il en service sur les écrans présents ?</summary>
    public bool HasSlideshow => Config.Enabled && Config.Active() is { } p && WallpaperLogic.Slots(p, Screens()).Any(x => WallpaperLogic.Rotates(x.Surface, x.Slot));

    /// <summary>Image suivante (1) ou précédente (-1) de chaque diaporama, sans attendre.</summary>
    public void Step(int direction)
    {
        if (!Config.Enabled || _state.Released) return;
        _step = direction;
        if (_work is null) OnTimer();
        else { _work.Cancel(); _timer.Start(); }
    }

    public void SetPaused(bool paused)
    {
        _state.Paused = paused;
        SaveState();
        Arm();
        _engine.RaiseStateChanged();
    }

    private Func<WallpaperSlideshow, bool> Suspended()
    {
        var c = _platform.Conditions;
        bool paused = _state.Paused, full = _platform.ExclusiveFullscreenRunning();
        return s => paused || (s.PauseBattery && c.OnBattery) || (s.PauseLocked && c.Locked) || (s.PauseFullscreen && full);
    }

    private DateTimeOffset DueOf(WallpaperSurface surface, DateTimeOffset since, DateTimeOffset now) =>
        WallpaperShow.Due(surface.Slideshow, since > now ? now : since, Zone); // horloge reculée entre-temps

    /// <summary>
    /// Arme l'unique minuteur sur la prochaine échéance : image à changer, début ou fin d'une plage horaire. Rien à faire, pas
    /// de minuteur. Le plein écran exclusif n'émet pas d'événement : il est regardé de nouveau chaque minute, une fois l'heure passée.
    /// </summary>
    private void Arm()
    {
        _due?.Dispose();
        _due = null;
        if (_disposed || !Config.Enabled || _state.Released || Config.Active() is not { } profile || _platform.BackgroundLocked) return;
        var now = Now();
        var next = WallpaperShow.NextBoundary(Config.Triggers, now, Zone);
        var conditions = _platform.Conditions;
        string? ask = null;
        foreach (var key in WallpaperLogic.Slots(profile, Screens()).Select(x => WallpaperOnline.KeyOf(x.Surface)).OfType<string>().Distinct())
        {
            var due = OnlineDue(key, now);
            if (due <= now) ask ??= key; // les suivantes une fois celle-ci reçue
            else if (next is null || due < next) next = due;
        }
        foreach (var (surface, slot) in WallpaperLogic.Slots(profile, Screens()).Where(x => WallpaperLogic.Rotates(x.Surface, x.Slot)))
        {
            var show = surface.Slideshow;
            if (_state.Paused || (show.PauseBattery && conditions.OnBattery) || (show.PauseLocked && conditions.Locked)) continue;
            var due = DueOf(surface, _state.Slots.GetValueOrDefault(Key(profile.Name, slot.Id))?.Since ?? _lastTry, now);
            if (due <= now && show.PauseFullscreen && _platform.ExclusiveFullscreenRunning()) due = now.AddMinutes(1);
            if (next is null || due < next) next = due;
        }
        if (next is { } at)
        {
            if (at < _notBefore) at = _notBefore;
            _due = _platform.CreateTimer((int)Math.Clamp((at - now).TotalMilliseconds + 1, 50, TimeSpan.FromHours(24).TotalMilliseconds), OnDue);
            _due.Start();
        }
        if (ask is not null && _fetching is null) Fetch(ask);
    }

    private void OnDue()
    {
        _due?.Stop();
        Follow();
        if (_work is null) OnTimer(); // réarme à la fin
    }

    private void OnConditionsChanged()
    {
        if (!Config.Enabled) return;
        Follow();
        if (_work is null) Arm();
    }

    /// <summary>Choisit les images des emplacements qui n'en ont pas, et change celles qui le doivent. En arrière-plan.</summary>
    /// <returns>Vrai si une image a changé.</returns>
    private bool Choose(WallpaperProfile profile, IReadOnlyList<WallpaperScreen> screens, Dictionary<string, Current> slots, Dictionary<string, WallpaperCursor> cursors,
        IReadOnlyCollection<string> excluded, int step, bool starting, Func<WallpaperSlideshow, bool> suspended, DateTimeOffset now)
    {
        bool changed = false;
        foreach (var group in WallpaperLogic.Slots(profile, screens).Where(x => WallpaperLogic.Rotates(x.Surface, x.Slot)).GroupBy(x => x.Surface))
        {
            var (surface, all) = (group.Key, group.Select(x => x.Slot).ToList());
            string K(WallpaperSlot s) => Key(profile.Name, s.Id);
            bool Good(string file) => !_bad.Contains(file) && !excluded.Contains(file) && File.Exists(file);
            void Show(WallpaperSlot s, string file)
            {
                changed |= slots.GetValueOrDefault(K(s))?.File != file;
                slots[K(s)] = new(file, now);
            }
            List<string> Past(WallpaperSlot s) => _history.TryGetValue(K(s), out var h) ? h.Files : slots.GetValueOrDefault(K(s)) is { } c ? [c.File] : [];
            int At(WallpaperSlot s) => _history.TryGetValue(K(s), out var h) ? h.At : Past(s).Count - 1;

            var missing = all.Where(s => !Is(slots.GetValueOrDefault(K(s)), surface, Pictures) || !Good(slots[K(s)].File)).ToList();
            if (step != 0 && missing.Count == 0)
            {
                // Dans l'historique : revenir en arrière, ou refaire le chemin.
                var back = all.Where(s => At(s) + step >= 0 && At(s) + step < Past(s).Count && Good(Past(s)[At(s) + step]) && WallpaperShow.Belongs(surface, Past(s)[At(s) + step], Pictures)).ToList();
                foreach (var s in back)
                {
                    var (files, at) = (Past(s), At(s) + step);
                    _history[K(s)] = (files, at);
                    Show(s, files[at]);
                }
                if (back.Count > 0 || step < 0) continue;
            }
            var show = surface.Slideshow;
            bool turn = step > 0 || (!suspended(show) && ((starting && show.AtStart) || all.Any(s => slots.GetValueOrDefault(K(s)) is { } c && DueOf(surface, c.Since, now) <= now)));
            var todo = turn ? all : missing;
            if (todo.Count == 0) continue;

            var prefix = Key(profile.Name, string.Join("|", surface.Monitors)) + "\n";
            var mine = cursors.Where(c => c.Key.StartsWith(prefix, StringComparison.Ordinal)).ToDictionary(c => c.Key[prefix.Length..], c => c.Value);
            var current = all.Where(s => slots.ContainsKey(K(s))).ToDictionary(s => s.Id, s => slots[K(s)].File);
            var picked = WallpaperShow.Next(surface, todo, current, Pool(surface).Where(f => !excluded.Contains(f.Path)).ToList(), mine, Size, () => Random.Shared.Next());
            foreach (var (k, c) in mine) cursors[prefix + k] = c;
            foreach (var s in todo)
            {
                if (!picked.TryGetValue(s.Id, out var file)) // rien d'utilisable : nouvel essai à la prochaine échéance
                {
                    if (slots.TryGetValue(K(s), out var c)) slots[K(s)] = c with { Since = now };
                    continue;
                }
                var past = Past(s).Take(At(s) + 1).Append(file).TakeLast(50).ToList();
                _history[K(s)] = (past, past.Count - 1);
                Show(s, file);
            }
        }
        return changed;
    }

    /// <summary>Images d'une source. Les fichiers restés dans le nuage sont ignorés : les lire les téléchargerait.</summary>
    private List<WallpaperFile> Pool(WallpaperSurface s)
    {
        bool dated = s.Slideshow.Order == WallpaperOrder.Date;
        WallpaperFile Of(string f) => new(f, dated ? File.GetLastWriteTimeUtc(f) : default);
        if (s.Source == WallpaperSource.Image) return s.Files.Select(Of).ToList();
        const FileAttributes recall = (FileAttributes)0x400000; // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS
        var options = new EnumerationOptions { RecurseSubdirectories = s.Subfolders, MaxRecursionDepth = 20, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.Offline | recall };
        return WallpaperShow.FoldersOf(s, Pictures).Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*", options))
            .Where(f => WallpaperShow.Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Select(Of).ToList();
    }

    private (int, int)? Size(string file)
    {
        if (_bad.Contains(file)) return null;
        if (_sizes.TryGetValue(file, out var known)) return known;
        if (!File.Exists(file)) return null;
        if (_platform.ImageSize(file) is not { } size)
        {
            if (_told.Add(file)) Log.Warn("Image de fond ignorée, illisible ou trop grande : " + file);
            return null;
        }
        if (_sizes.Count > 20_000) _sizes.Clear();
        return _sizes[file] = size;
    }

    // ── Images en ligne ──

    private string? OnlineFile(WallpaperSurface s) =>
        WallpaperOnline.KeyOf(s) is { } key && _state.Online.GetValueOrDefault(key) is { File.Length: > 0 } o && File.Exists(o.File) ? o.File : null;

    /// <summary>Une réponse par jour, bonne ou mauvaise. Sans réponse, nouvel essai plus tard.</summary>
    private DateTimeOffset OnlineDue(string key, DateTimeOffset now) =>
        _state.Online.GetValueOrDefault(key) is { } o && o.Day >= WallpaperOnline.Day(now) ? WallpaperOnline.NextDay(now) : _retry.GetValueOrDefault(key);

    /// <summary>Où en est la source en ligne d'une surface, pour la page. <c>Problem</c> : l'image du jour manque.</summary>
    public (string Title, string Credit, string Problem, bool Busy) OnlineStatus(WallpaperSurface surface)
    {
        var key = WallpaperOnline.KeyOf(surface);
        var o = key is null ? null : _state.Online.GetValueOrDefault(key);
        return (o?.Title ?? "", o?.Credit ?? "", o?.Problem ?? "", key is not null && key == _fetching);
    }

    /// <summary>Nom à afficher pour une image : son titre si elle vient d'Internet.</summary>
    public string NameOf(string file) => _state.Online.Values.FirstOrDefault(o => o.File == file) is { Title.Length: > 0 } o ? o.Title : Path.GetFileName(file);

    /// <summary>Nouvel essai demandé par l'utilisateur, même si le serveur a déjà répondu aujourd'hui.</summary>
    public void RetryOnline(WallpaperSurface surface)
    {
        if (WallpaperOnline.KeyOf(surface) is not { } key || _fetching is not null) return;
        _retry.Remove(key);
        if (_state.Online.TryGetValue(key, out var o)) _state.Online = new(_state.Online) { [key] = o with { Day = default } };
        if (_work is null) Arm(); // sinon, à la fin du travail en cours
    }

    /// <summary>
    /// Demande une image, sans retenir la composition des autres écrans : elle est appliquée une fois sur le disque. Appelée
    /// seulement par <see cref="Arm"/>, donc jamais si la fonction est désactivée ou si l'utilisateur a repris la main.
    /// </summary>
    private async void Fetch(string key)
    {
        _fetching = key;
        var now = Now();
        var old = _state.Online.GetValueOrDefault(key) ?? new("", default, "", "", "");
        Online? next = null;
        _engine.RaiseStateChanged();
        try
        {
            var image = await Download(key, _stop.Token);
            var file = Path.Combine(OnlineFolder, $"{Guid.NewGuid():N}{image.Extension}");
            bool good = false;
            await Run(() =>
            {
                Directory.CreateDirectory(OnlineFolder);
                File.WriteAllBytes(file, image.Data);
                good = _platform.ImageSize(file) is not null;
            });
            next = good ? new(file, WallpaperOnline.Day(now), image.Title, image.Credit, "") : old with { Day = WallpaperOnline.Day(now), Problem = L.T("L'image reçue est illisible ou trop grande. Prochain essai demain.") };
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ex is WallpaperOnlineException) Log.Warn("Image en ligne : " + ex.Message);
            else Log.Error("Image en ligne", ex);
            bool answered = ex is WallpaperOnlineException { Answered: true };
            if (!answered) _retry[key] = now.AddMinutes(30);
            next = old with { Day = answered ? WallpaperOnline.Day(now) : old.Day, Problem = ex.Message };
        }
        _fetching = null;
        if (_disposed) return;
        if (next is not null && Config.Enabled) // désactivée entre-temps : rien à garder
        {
            var used = Config.Profiles.SelectMany(p => p.Surfaces).Select(WallpaperOnline.KeyOf).Append(key).ToHashSet();
            _state.Online = _state.Online.Where(o => used.Contains(o.Key) && o.Key != key).Append(new(key, next)).ToDictionary();
            SaveState();
        }
        await Run(CleanOnline);
        if (_disposed) return;
        _wanted = "?";
        OnStateChanged();
        _engine.RaiseStateChanged();
    }

    private void CleanOnline()
    {
        if (!Directory.Exists(OnlineFolder)) return;
        var keep = _state.Online.Values.Select(o => o.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(OnlineFolder))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(f), "N", out _) && !keep.Contains(f))
                try { File.Delete(f); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Debug("Image en ligne gardée : " + ex.Message); }
    }

    // ── Déclencheurs ──

    private void OnSnapshotRestored(string name)
    {
        if (!Config.Enabled) return;
        _state.Workspace = name;
        Follow(restored: true);
    }

    /// <summary>
    /// Applique le profil du premier déclencheur qui correspond, si l'état du PC vient de changer. Sinon le profil choisi à la
    /// main reste ; modifier les déclencheurs ne les évalue pas non plus.
    /// </summary>
    private void Follow(bool restored = false)
    {
        var cfg = Config;
        if (!cfg.Enabled || cfg.Triggers.Count == 0) { _rules = null; return; }
        var now = TimeZoneInfo.ConvertTime(Now(), Zone);
        var moment = new WallpaperMoment(MonitorIds.SetKey(_engine.MonitorStates.Select(m => m.Id)), _platform.Conditions.DarkTheme, TimeOnly.FromDateTime(now.DateTime), _state.Workspace);
        var (rules, signature) = (JsonSerializer.Serialize(cfg.Triggers), WallpaperShow.Signature(cfg.Triggers, moment));
        bool changed = restored || (_state.Moment is { } before && before != signature && (_rules is null || _rules == rules));
        _rules = rules;
        if (_state.Moment != signature) { _state.Moment = signature; SaveState(); }
        if (!changed || _state.Released || WallpaperShow.Choose(cfg.Triggers, moment) is not { } name || cfg.Active()?.Name == name || cfg.Profiles.All(p => p.Name != name)) return;
        cfg.ActiveProfile = name;
        _settings = Settings(); // ce n'est pas l'utilisateur : ne pas reprendre la main sur un fond choisi dans le système
        Log.Info($"Fond d'écran : profil « {name} » choisi par un déclencheur.");
        _saveConfig();
        _engine.RaiseStateChanged();
    }

    // ── Application ──

    /// <summary>Lit le fond actuel, sans rien modifier.</summary>
    public async Task<DesktopBackground> ReadAsync()
    {
        DesktopBackground? now = null;
        await Run(() => now = _platform.ReadBackground());
        return now!;
    }

    /// <summary>Un fond différent de celui posé par Sector, sur un écran où il en avait posé un.</summary>
    private bool ChangedOutside(DesktopBackground now, IReadOnlyDictionary<string, Shown> shown) =>
        now.Images.Any(i => shown.ContainsKey(i.Key) && !Ours(i.Value));

    private bool Ours(string file) => new[] { _folder, Former }.Any(d => file.StartsWith(d, StringComparison.OrdinalIgnoreCase));

    /// <summary>Dossier utilisé jusqu'à la 1.7.0, sous le nom SplitScreen : le fond affiché et la copie de l'original peuvent y être encore.</summary>
    private string Former => Path.GetFullPath(Path.Combine(_folder, "..", "..", "SplitScreen", "wallpaper"));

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
        Log.Info("Fond d'écran changé hors de Sector : il n'y touche plus.");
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
            _notBefore = Now().AddMinutes(1);
            Problems = new Dictionary<string, string> { [""] = ex.Message };
        }
        finally { _work = null; }
        if (_disposed) return;
        Arm();
        _engine.RaiseStateChanged();
    }

    private async Task Apply(CancellationToken stop)
    {
        if (_platform.BackgroundLocked) return;
        bool byUser = Settings() != _settings;
        if (_state.Released && !byUser) return;

        _lastTry = Now();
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
            var start = WallpaperLogic.FromCurrent(screens.Select(s => (s.Id, now.Images.GetValueOrDefault(s.Id, ""))).ToList(), now.Fit, now.Span, now.Color);
            Config.Profiles.RemoveAll(p => p.Surfaces.Count == 0);
            Config.Profiles.Add(start);
            Config.ActiveProfile = start.Name;
            _saveConfig();
            _wanted = Wanted();
        }
        var settings = Settings();
        var profile = JsonSerializer.Deserialize<WallpaperProfile>(settings)!; // copie : la page modifie l'original pendant le travail
        var excluded = Config.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suspended = Suspended();
        var (step, starting, time) = (_step, _starting, Now());
        (_step, _starting) = (0, false);
        var names = Config.Profiles.Select(p => p.Name + "\n").ToList();
        bool Kept(string key) => names.Any(n => key.StartsWith(n, StringComparison.Ordinal));
        var slots = _state.Slots.Where(s => Kept(s.Key)).ToDictionary(s => s.Key, s => s.Value);
        var cursors = _state.Cursors.Where(s => Kept(s.Key)).ToDictionary(s => s.Key, s => s.Value);
        bool changed = false;
        await Run(() => changed = Choose(profile, screens, slots, cursors, excluded, step, starting, suspended, time));
        (_state.Slots, _state.Cursors) = (slots, cursors);
        if (changed) _engine.RaiseStateChanged(); // l'aperçu n'attend pas la composition
        stop.ThrowIfCancellationRequested();

        var before = new Dictionary<string, Shown>(_state.Shown);
        var shown = new Dictionary<string, Shown>();
        var problems = new Dictionary<string, string>();
        var waiting = new List<string>(); // image en ligne pas encore reçue
        // Reprise si une image du diaporama se révèle abîmée : la page lit les emplacements pendant ce temps, d'où les copies.
        (slots, cursors) = (new(slots), new(cursors));
        await Run(() =>
        {
            Directory.CreateDirectory(_folder);
            var ready = new Dictionary<string, Shown>();
            for (int attempt = 0; ; attempt++)
            {
                var rotating = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var plans = WallpaperLogic.Plan(profile, screens, (s, slot) =>
                {
                    if (WallpaperOnline.IsOnline(s)) return OnlineFile(s);
                    if (!WallpaperLogic.Rotates(s, slot)) return WallpaperLogic.Fixed(s, slot);
                    if (slots.GetValueOrDefault(Key(profile.Name, slot.Id)) is not { } c || !Is(c, s, Pictures) || _bad.Contains(c.File) || excluded.Contains(c.File) || !File.Exists(c.File)) return null; // disque absent : garder le fond
                    rotating.Add(c.File);
                    return c.File;
                });
                problems.Clear();
                waiting.Clear();
                foreach (var s in screens.Where(s => WallpaperLogic.SurfaceOf(profile, s.Id) is not null && plans.All(p => p.MonitorId != s.Id)))
                    if (WallpaperLogic.SurfaceOf(profile, s.Id) is not { } surface || !WallpaperOnline.IsOnline(surface)) problems[s.Id] = L.T("Aucune image utilisable dans cette source.");
                    else if (OnlineStatus(surface).Problem is { Length: > 0 } problem) problems[s.Id] = problem;
                    else waiting.Add(s.Id);
                var todo = new List<(WallpaperPlan Plan, string File)>();
                var keys = new Dictionary<string, string>();
                foreach (var p in plans)
                {
                    var key = keys[p.MonitorId] = JsonSerializer.Serialize(p) + string.Join('|', p.Cells.Select(c => c.File).Distinct().Select(f => File.GetLastWriteTimeUtc(f).Ticks));
                    if (ready.TryGetValue(p.MonitorId, out var done) && done.Key == key) continue;
                    ready.Remove(p.MonitorId);
                    if (before.TryGetValue(p.MonitorId, out var old) && old.Key == key && File.Exists(old.File) && now.Images.GetValueOrDefault(p.MonitorId) == old.File) shown[p.MonitorId] = old;
                    else todo.Add((p, Path.Combine(_folder, $"{Guid.NewGuid():N}.png")));
                }
                var failures = _platform.ComposeBackground(todo, stop);
                stop.ThrowIfCancellationRequested();
                foreach (var (p, file) in todo)
                    if (failures.TryGetValue(p.MonitorId, out var f)) problems[p.MonitorId] = f.Reason;
                    else ready[p.MonitorId] = new(file, keys[p.MonitorId]);
                var damaged = failures.Values.Where(f => rotating.Contains(f.File)).ToList();
                if (damaged.Count == 0 || attempt == 5) break;
                foreach (var f in damaged) if (_bad.Add(f.File)) Log.Warn("Image de fond ignorée : " + f.Reason);
                Choose(profile, screens, slots, cursors, excluded, 0, false, _ => true, time);
            }
            if (ready.Count > 0) _platform.SetBackground(ready.ToDictionary(r => r.Key, r => r.Value.File));
            foreach (var (id, s) in ready) shown[id] = s;
            foreach (var id in problems.Keys.Concat(waiting)) if (before.TryGetValue(id, out var old) && Ours(now.Images.GetValueOrDefault(id, ""))) shown[id] = old; // le fond actuel reste
        });
        (_state.Slots, _state.Cursors) = (slots, cursors);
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
                Images = original.Images.ToDictionary(i => i.Key, i => new[] { i.Value, Backup(i.Value), Path.Combine(Former, Path.GetFileName(Backup(i.Value))) }.FirstOrDefault(File.Exists) ?? i.Value),
            };
            _platform.RestoreBackground(back);
            used = back.Images.Values; // et non relu : Windows répond encore l'ancien fond, et l'image rétablie serait effacée
        });
        _state = new();
        _settings = Off;
        Problems = new Dictionary<string, string>();
        File.Delete(_statePath);
        // Les copies de secours restent si le système les affiche : l'image d'origine avait disparu.
        await Run(() => { Clean(used); CleanOnline(); });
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
        _platform.ConditionsChanged -= OnConditionsChanged;
        _engine.SnapshotRestored -= OnSnapshotRestored;
        _due?.Dispose();
        _stop.Cancel();
        _work?.Cancel();
        _timer.Dispose();
    }
}
