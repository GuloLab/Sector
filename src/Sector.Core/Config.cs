using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Sector.Core;

/// <summary>Effet du bouton Agrandir de Windows (et du double-clic sur la barre de titre, de Win+↑).</summary>
public enum MaximizeMode
{
    /// <summary>Agrandir = écran entier ; un bouton ajouté à gauche des boutons de la fenêtre agrandit dans la zone.</summary>
    Button,
    /// <summary>Agrandir = dans la zone, sans bouton (comportement 1.1).</summary>
    Native,
    /// <summary>Agrandir = écran entier, sans bouton.</summary>
    Off,
}

public sealed class AppConfig
{
    public const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>Marge entre zones, en pixels à 96 ppp (mise à l'échelle par moniteur).</summary>
    public int Gap { get; set; } = 8;

    /// <summary>Disposition appliquée à un moniteur jamais vu.</summary>
    public string DefaultLayoutId { get; set; } = "grid2x2";

    /// <summary>Langue de l'interface : « auto » (celle de Windows) ou un code de <see cref="L.Languages"/>.
    /// Lue au démarrage seulement.</summary>
    public string Language { get; set; } = "auto";

    /// <summary>Effet du bouton Agrandir ; « Button » ajoute le bouton « Agrandir dans la zone ».</summary>
    public MaximizeMode MaximizeMode { get; set; } = MaximizeMode.Button;

    /// <summary>Ancienne clé (v1), lue seulement pour la migration vers <see cref="MaximizeMode"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? MaximizeInZone { get; set; }

    /// <summary>Exécutables dont la barre de titre ne reçoit pas le bouton « Agrandir dans la zone ».</summary>
    public List<string> CaptionButtonHiddenFor { get; set; } = new();

    /// <summary>Le plein écran sans bordure (F11, vidéo) est limité à la zone.</summary>
    public bool FullscreenInZone { get; set; } = true;

    /// <summary>Après un changement d'écrans, replacer les fenêtres dans leurs zones.</summary>
    public bool ResnapOnDisplayChange { get; set; } = true;

    /// <summary>Lancé à l'ouverture de session, Sector reste dans la zone de notification.</summary>
    public bool StartMinimized { get; set; } = true;

    /// <summary>Chercher une nouvelle version au démarrage : jamais sans que l'utilisateur l'ait demandé.</summary>
    public bool CheckUpdates { get; set; }

    /// <summary>Jour de la dernière réponse de GitHub à la vérification du démarrage.</summary>
    public DateOnly? UpdateChecked { get; set; }

    /// <summary>Dernière version trouvée.</summary>
    public string? UpdateFound { get; set; }

    /// <summary>Touche à maintenir pendant un glisser pour afficher les zones (« Shift »).</summary>
    public string DragModifier { get; set; } = "Shift";

    /// <summary>Action → combinaison (« Ctrl+Alt+Win+Enter »). Chaîne vide = désactivé.</summary>
    public Dictionary<HotkeyAction, string> Hotkeys { get; set; } = DefaultHotkeys.Create();

    /// <summary>Clé de configuration d'écrans → (identifiant de moniteur → identifiant de disposition).</summary>
    public Dictionary<string, Dictionary<string, string>> MonitorSets { get; set; } = new();

    public List<LayoutDefinition> CustomLayouts { get; set; } = new();

    /// <summary>Exécutables jamais gérés (ex. « obs64.exe »), insensible à la casse.</summary>
    public List<string> IgnoredProcesses { get; set; } = new();

    public List<WindowRule> Rules { get; set; } = new();

    public List<Snapshot> Snapshots { get; set; } = new();

    /// <summary>Fonds d'écran (Windows).</summary>
    public WallpaperConfig Wallpaper { get; set; } = new();

    public LayoutDefinition? FindLayout(string? id) =>
        id is null ? null : CustomLayouts.FirstOrDefault(l => l.Id == id) ?? LayoutTemplates.Find(id);

    /// <summary>Dispositions proposées, dans l'ordre de défilement (modèles puis personnalisées).</summary>
    public IReadOnlyList<LayoutDefinition> AllLayouts() => LayoutTemplates.All.Concat(CustomLayouts).ToList();

    public string LayoutIdFor(string setKey, string monitorId) =>
        MonitorSets.TryGetValue(setKey, out var m) && m.TryGetValue(monitorId, out var id) && FindLayout(id) is not null
            ? id
            : FindLayout(DefaultLayoutId) is not null ? DefaultLayoutId : LayoutDefinition.FullId;

    public void SetLayout(string setKey, string monitorId, string layoutId)
    {
        if (!MonitorSets.TryGetValue(setKey, out var m)) MonitorSets[setKey] = m = new();
        m[monitorId] = layoutId;
    }
}

/// <summary>Règle par application (V2).</summary>
public sealed class WindowRule
{
    /// <summary>Nom de l'exécutable (« outlook.exe »), insensible à la casse. Obligatoire.</summary>
    public string Process { get; set; } = "";
    public string? ClassName { get; set; }
    public string? TitleContains { get; set; }
    /// <summary>« Zone » (placer) ou « Ignore » (ne jamais gérer).</summary>
    public RuleAction Action { get; set; } = RuleAction.Zone;
    /// <summary>Numéro de moniteur (1 = principal, puis de gauche à droite).</summary>
    public int Monitor { get; set; } = 1;
    /// <summary>Numéros de zones (1..n) ; plusieurs = étirement.</summary>
    public List<int> Zones { get; set; } = new() { 1 };
    public bool Maximize { get; set; }
}

public enum RuleAction { Zone, Ignore }

/// <summary>Instantané nommé d'un espace de travail (V2).</summary>
public sealed class Snapshot
{
    public string Name { get; set; } = "";
    public string? Hotkey { get; set; }
    public List<SnapshotEntry> Entries { get; set; } = new();
}

public sealed class SnapshotEntry
{
    public string Process { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string Title { get; set; } = "";
    public string MonitorId { get; set; } = "";
    /// <summary>Zones (index 0..n-1) ; vide = position libre <see cref="Rect"/>.</summary>
    public List<int> Zones { get; set; } = new();
    public bool Maximized { get; set; }
    public RectI? Rect { get; set; }
}

public static class ConfigStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = null,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Lecture : un null inattendu est refusé. L'écriture, elle, doit toujours réussir.</summary>
    private static readonly JsonSerializerOptions Strict = new(Json) { RespectNullableAnnotations = true };
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <param name="Warnings">Vide si tout le contenu a été repris.</param>
    /// <param name="Error">Raison si rien n'a pu être lu, sinon null.</param>
    public sealed record LoadResult(AppConfig Config, bool Migrated, IReadOnlyList<string> Warnings, string? Error = null);

    /// <summary>
    /// Lit, migre et complète une configuration. Ne lève jamais : un JSON invalide donne la configuration par défaut, une valeur
    /// inconnue (faute de frappe, version plus récente) est seule ignorée.
    /// </summary>
    public static LoadResult Parse(string? json)
    {
        var warnings = new List<string>();
        if (json is null) return new(new AppConfig(), true, warnings);
        try
        {
            using var doc = JsonDocument.Parse(json, Lenient);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("la racine doit être un objet");
            int version = !doc.RootElement.TryGetProperty("version", out var v) ? 0
                : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : AppConfig.CurrentVersion;
            var cfg = Read(json, warnings);
            DropNulls(cfg, warnings);
            bool migrated = Migrate(cfg, version, warnings);
            Normalize(cfg, warnings);
            return new(cfg, migrated, warnings);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException) // ArgumentException : clé en double
        {
            warnings.Add(L.F("Configuration illisible, valeurs par défaut utilisées : {0}", ex.Message));
            return new(new AppConfig(), true, warnings, ex.Message);
        }
    }

    /// <summary>Désérialise ; si une valeur est refusée, écarte seulement la clé, ou l'élément de liste, qui la contient.</summary>
    private static AppConfig Read(string json, List<string> warnings)
    {
        try { return JsonSerializer.Deserialize<AppConfig>(json, Strict)!; }
        catch (JsonException) { }
        var root = JsonNode.Parse(json, documentOptions: Lenient)!.AsObject();
        foreach (var (name, value) in root.ToList())
        {
            if (Accepts(name, value)) continue;
            if (value is JsonObject map)
            {
                foreach (var (key, child) in map.ToList())
                    if (!Accepts(name, new JsonObject { [key] = child?.DeepClone() })) { map.Remove(key); Skip($"{name}.{key}"); }
            }
            else if (value is JsonArray list)
            {
                for (int i = list.Count - 1; i >= 0; i--)
                    if (!Accepts(name, new JsonArray(list[i]?.DeepClone()))) { list.RemoveAt(i); Skip($"{name}[{i}]"); }
            }
            if (!Accepts(name, value)) { root.Remove(name); Skip(name); }
        }
        return root.Deserialize<AppConfig>(Strict)!;

        void Skip(string what) => warnings.Add(L.F("Réglage non reconnu, ignoré : {0}", what));
        static bool Accepts(string name, JsonNode? value)
        {
            try { new JsonObject { [name] = value?.DeepClone() }.Deserialize<AppConfig>(Strict); return true; }
            catch (JsonException) { return false; }
        }
    }

    /// <summary>« null » reste permis comme élément de liste, et un champ absent d'une disposition vaut null.</summary>
    private static void DropNulls(AppConfig cfg, List<string> warnings)
    {
        cfg.Rules.RemoveAll(r => r is null);
        cfg.Snapshots.RemoveAll(s => s is null);
        foreach (var s in cfg.Snapshots) s.Entries.RemoveAll(e => e is null);
        cfg.IgnoredProcesses.RemoveAll(p => p is null);
        cfg.CaptionButtonHiddenFor.RemoveAll(p => p is null);
        foreach (var (key, set) in cfg.MonitorSets.ToList()) if (set is null) cfg.MonitorSets.Remove(key);
        foreach (var (action, text) in cfg.Hotkeys.ToList()) if (text is null) cfg.Hotkeys[action] = "";
        cfg.CustomLayouts.RemoveAll(l => l is null);
        if (cfg.CustomLayouts.RemoveAll(l => l.Id is null || l.Name is null || l.Zones is null || l.Zones.Any(z => z is null)) > 0)
            warnings.Add(L.F("Réglage non reconnu, ignoré : {0}", "customLayouts"));
    }

    private static bool Migrate(AppConfig cfg, int fromVersion, List<string> warnings)
    {
        if (fromVersion > AppConfig.CurrentVersion)
        {
            warnings.Add(L.F("Configuration de version {0} plus récente que l'application ({1}) ; champs inconnus ignorés.", fromVersion, AppConfig.CurrentVersion));
            cfg.Version = AppConfig.CurrentVersion;
            return true;
        }
        if (fromVersion < 2)
        {
            // v0 (sans champ « version ») : les champs absents ont pris leurs valeurs par défaut.
            // v1 → v2 : « maximizeInZone: false » devient « Off » ; sinon le nouveau mode « Button ».
            cfg.MaximizeMode = cfg.MaximizeInZone == false ? MaximizeMode.Off : MaximizeMode.Button;
            cfg.MaximizeInZone = null;
            // Mod+M (nouveau) ne doit pas voler un raccourci déjà donné à une action ou à un espace de travail.
            if (cfg.Hotkeys?.GetValueOrDefault(HotkeyAction.MaximizeInZone) is { } mz && Hotkey.Parse(mz) is { } mzk
                && (cfg.Hotkeys.Any(kv => kv.Key != HotkeyAction.MaximizeInZone && Hotkey.Parse(kv.Value) == mzk)
                    || (cfg.Snapshots ?? new()).Any(snap => Hotkey.Parse(snap.Hotkey) == mzk)))
                cfg.Hotkeys[HotkeyAction.MaximizeInZone] = "";
            cfg.Version = 2;
            return true;
        }
        return false;
    }

    private static void Normalize(AppConfig cfg, List<string> warnings)
    {
        cfg.Gap = Math.Clamp(cfg.Gap, 0, 100);
        cfg.Hotkeys ??= new();
        // Action ajoutée par une nouvelle version : son raccourci par défaut seulement s'il est libre
        // (pas déjà pris par une autre action ni par un espace de travail).
        var used = cfg.Hotkeys.Values.Concat((cfg.Snapshots ?? new()).Select(s => s.Hotkey))
            .Select(Hotkey.Parse).OfType<Hotkey>().ToHashSet();
        foreach (var (action, def) in DefaultHotkeys.Create())
            if (!cfg.Hotkeys.ContainsKey(action))
                cfg.Hotkeys[action] = Hotkey.Parse(def) is { } hk && used.Add(hk) ? def : "";
        foreach (var (action, text) in cfg.Hotkeys.ToList())
            if (!string.IsNullOrEmpty(text) && Hotkey.Parse(text) is null)
            {
                warnings.Add(L.F("Raccourci invalide pour {0} : « {1} » (désactivé).", action, text));
                cfg.Hotkeys[action] = "";
            }
        cfg.MonitorSets ??= new();
        cfg.CustomLayouts ??= new();
        cfg.IgnoredProcesses ??= new();
        cfg.CaptionButtonHiddenFor ??= new();
        cfg.MaximizeInZone = null;
        cfg.Rules ??= new();
        cfg.Snapshots ??= new();
        cfg.Wallpaper ??= new();
        WallpaperLogic.Normalize(cfg.Wallpaper, warnings);
        cfg.DragModifier = string.IsNullOrWhiteSpace(cfg.DragModifier) ? "Shift" : cfg.DragModifier;
        foreach (var l in cfg.CustomLayouts.ToList())
        {
            var errors = l.Validate();
            if (errors.Count > 0 || LayoutTemplates.Find(l.Id) is not null)
            {
                warnings.Add(L.F("Disposition « {0} » ignorée : {1}.", l.Name, errors.Count > 0 ? string.Join(", ", errors) : L.T("identifiant réservé")));
                cfg.CustomLayouts.Remove(l);
            }
        }
        cfg.Rules.RemoveAll(r => string.IsNullOrWhiteSpace(r.Process));
    }

    public static string Serialize(AppConfig cfg) => JsonSerializer.Serialize(cfg, Json);

    /// <summary>
    /// Lit le fichier. S'il est illisible, la copie de secours prend le relais. Dès qu'une partie n'est pas reprise, l'original est
    /// gardé à côté : les enregistrements suivants le remplacent, lui puis la copie de secours.
    /// </summary>
    public static LoadResult Load(string path)
    {
        if (!File.Exists(path)) return Parse(null);
        var r = Parse(File.ReadAllText(path));
        if (r.Warnings.Count == 0) return r;
        if (r.Error is not null && File.Exists(path + ".bak") && Parse(File.ReadAllText(path + ".bak")) is { Error: null } backup)
            r = new(backup.Config, true, [L.F("Configuration illisible, copie de secours utilisée : {0}", r.Error), .. backup.Warnings], r.Error);
        // Nom tiré de la date du fichier : le relire ne crée pas de nouvelle copie.
        string kept = string.Create(CultureInfo.InvariantCulture, $"{path}.{File.GetLastWriteTime(path):yyyyMMdd-HHmmss}.bak");
        try { File.Copy(path, kept, overwrite: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return r; } // l'enregistrement échouera aussi
        return r with { Warnings = [L.F("Fichier d'origine conservé : {0}", Path.GetFileName(kept)), .. r.Warnings] };
    }

    /// <summary>Clé « language » de config.json, lue avant le chargement de la configuration (null si absente ou illisible).</summary>
    public static string? PeekLanguage(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("language", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// Si le dossier de configuration Sector n'a pas encore de config.json mais que l'ancien dossier SplitScreen en possède un,
    /// copie les fichiers de réglages (config.json, ui-state.json, wallpaper-state.json) sans supprimer l'ancien dossier.
    /// </summary>
    public static bool MigrateLegacyConfig(string configPath, string legacyConfigPath)
    {
        if (File.Exists(configPath) || !File.Exists(legacyConfigPath)) return false;
        try
        {
            string targetDir = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
            string sourceDir = Path.GetDirectoryName(Path.GetFullPath(legacyConfigPath))!;
            Directory.CreateDirectory(targetDir);
            File.Copy(legacyConfigPath, configPath, overwrite: false);
            foreach (var extra in new[] { "ui-state.json", "wallpaper-state.json" })
            {
                string src = Path.Combine(sourceDir, extra);
                string dst = Path.Combine(targetDir, extra);
                if (File.Exists(src) && !File.Exists(dst)) File.Copy(src, dst, overwrite: false);
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Écriture atomique (fichier temporaire puis remplacement) avec copie de secours.</summary>
    public static void Save(string path, AppConfig cfg)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, Serialize(cfg));
        if (File.Exists(path)) File.Copy(path, path + ".bak", overwrite: true);
        File.Move(tmp, path, overwrite: true);
    }
}
