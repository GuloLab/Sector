using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SplitScreen.Core;

public enum WallpaperFit { Fill, Fit, Stretch, Center, Tile }
/// <summary><c>Web</c> : image à une adresse ; <c>Nasa</c> : image astronomique du jour. Voir <see cref="WallpaperOnline"/>.</summary>
public enum WallpaperSource { Image, Folder, Color, Gradient, Web, Nasa }
/// <summary>Ce qui se voit là où l'image ne couvre pas l'écran.</summary>
public enum WallpaperBackdrop { Dominant, Color, Gradient, Blur }

/// <summary>Couleur unie (la première) ou dégradé de deux couleurs, « #RRGGBB ».</summary>
public sealed class WallpaperColors
{
    public string From { get; set; } = "#1F3A5F";
    public string To { get; set; } = "#0B1320";
    /// <summary>Direction du dégradé, en degrés : 0 = vers la droite, 90 = vers le bas.</summary>
    public int Angle { get; set; } = 90;
}

/// <summary>Place de l'image, après ajustement.</summary>
public sealed class WallpaperFraming
{
    /// <summary>En pour cent, de 100 à 400.</summary>
    public int Zoom { get; set; } = 100;
    /// <summary>Décalages en pour cent de la largeur et de la hauteur de l'écran, de -100 à 100.</summary>
    public int X { get; set; }
    public int Y { get; set; }
    /// <summary>En degrés, vers la droite.</summary>
    public int Rotate { get; set; }
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }
}

public enum WallpaperTone { Normal, Gray, Sepia, Invert }

/// <summary>Couleurs et effets ; luminosité, contraste et saturation de -100 à 100.</summary>
public sealed class WallpaperAdjust
{
    public WallpaperTone Tone { get; set; }
    public int Brightness { get; set; }
    public int Contrast { get; set; }
    public int Saturation { get; set; }
    public string Tint { get; set; } = "#3366CC";
    /// <summary>De 0 (aucune teinte) à 100.</summary>
    public int TintStrength { get; set; }
    public int Blur { get; set; }
    /// <summary>De 0 à 80 % : rend les icônes du bureau plus lisibles.</summary>
    public int Darken { get; set; }
}

public enum WallpaperOrder { Random, Name, Date }

/// <summary>Changement d'image, pour une source qui en a plusieurs.</summary>
public sealed class WallpaperSlideshow
{
    public const int MaxMinutes = 30 * 24 * 60;
    public int Minutes { get; set; } = 30;
    /// <summary>« HH:mm » : chaque jour à cette heure, au lieu de l'intervalle ; vide sinon.</summary>
    public string At { get; set; } = "";
    public bool AtStart { get; set; }
    /// <summary><see cref="WallpaperOrder.Name"/> suit l'ordre de la liste quand la source est une liste d'images.</summary>
    public WallpaperOrder Order { get; set; }
    /// <summary>Dossiers : images en largeur sur un écran en largeur, en hauteur sur un écran en hauteur.</summary>
    public bool MatchOrientation { get; set; } = true;
    /// <summary>Dossiers : images moins larges ignorées, en pixels.</summary>
    public int MinWidth { get; set; }
    public bool PauseFullscreen { get; set; } = true;
    public bool PauseBattery { get; set; } = true;
    public bool PauseLocked { get; set; } = true;
}

/// <summary>Une image, ou un diaporama, et l'endroit où elle s'affiche.</summary>
public sealed class WallpaperSurface
{
    /// <summary>Un écran : image propre. Plusieurs : image étendue sur le groupe. Vide : chaque écran cité nulle part ailleurs.</summary>
    public List<string> Monitors { get; set; } = new();
    /// <summary>Une image par zone de la disposition, et non une par écran.</summary>
    public bool PerZone { get; set; }
    public WallpaperSource Source { get; set; } = WallpaperSource.Image;
    public List<string> Files { get; set; } = new();
    /// <summary>Vide : le dossier Images de Windows.</summary>
    public List<string> Folders { get; set; } = new();
    public bool Subfolders { get; set; } = true;
    /// <summary>Adresse HTTPS de l'image.</summary>
    public string Address { get; set; } = "";
    public WallpaperSlideshow Slideshow { get; set; } = new();
    public WallpaperColors Colors { get; set; } = new();
    public WallpaperFit Fit { get; set; } = WallpaperFit.Fill;
    public WallpaperBackdrop Backdrop { get; set; } = WallpaperBackdrop.Dominant;
    public WallpaperColors BackdropColors { get; set; } = new();
    public WallpaperFraming Framing { get; set; } = new();
    public WallpaperAdjust Adjust { get; set; } = new();
    /// <summary>Image étendue : largeur des bords entre deux écrans voisins ; la partie cachée n'est pas affichée.</summary>
    public double BezelMm { get; set; }
    /// <summary>Image étendue : même échelle réelle sur des écrans de densités différentes.</summary>
    public bool PhysicalSize { get; set; }

    /// <summary>Première image de la liste.</summary>
    [JsonIgnore] public string File { get => Files.FirstOrDefault() ?? ""; set => Files = value.Length > 0 ? [value] : []; }

    /// <summary>Copie complète, pour d'autres écrans.</summary>
    public WallpaperSurface For(IEnumerable<string> monitors)
    {
        var copy = JsonSerializer.Deserialize<WallpaperSurface>(JsonSerializer.Serialize(this))!;
        copy.Monitors = monitors.ToList();
        return copy;
    }

    /// <summary>Copie réduite à ce qui se dessine : changer l'intervalle du diaporama ne recompose rien.</summary>
    internal WallpaperSurface Look()
    {
        var copy = For([]);
        (copy.Files, copy.Folders, copy.Address, copy.Slideshow) = ([], [], "", new());
        return copy;
    }
}

public sealed class WallpaperProfile
{
    public string Name { get; set; } = "";
    public string? Hotkey { get; set; }
    public List<WallpaperSurface> Surfaces { get; set; } = new();
}

/// <summary>Clé « wallpaper » de config.json.</summary>
public sealed class WallpaperConfig
{
    /// <summary>Faux : SplitScreen ne lit ni n'écrit aucun fond d'écran.</summary>
    public bool Enabled { get; set; }
    public string ActiveProfile { get; set; } = "";
    /// <summary>Raccourci « image suivante ».</summary>
    public string? NextHotkey { get; set; }
    public List<WallpaperProfile> Profiles { get; set; } = new();
    /// <summary>Le premier qui correspond choisit le profil.</summary>
    public List<WallpaperTrigger> Triggers { get; set; } = new();
    /// <summary>Images à ne plus jamais montrer dans un diaporama.</summary>
    public List<string> Excluded { get; set; } = new();

    public WallpaperProfile? Active() => Profiles.FirstOrDefault(p => p.Name == ActiveProfile) ?? Profiles.FirstOrDefault();
}

public readonly record struct RectD(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;
}

/// <summary>Écran vu par la composition ; taille physique nulle si elle est inconnue.</summary>
/// <param name="Zones">Zones de la disposition, dans le même repère que <paramref name="Bounds"/>.</param>
public sealed record WallpaperScreen(string Id, RectI Bounds, int Dpi, int MmWidth = 0, int MmHeight = 0, IReadOnlyList<RectI>? Zones = null);

/// <summary>Emplacement d'une image : un écran, un groupe d'écrans ou une zone. <paramref name="Index"/> parmi <paramref name="Count"/> sur l'écran.</summary>
/// <param name="Area">Place sur la toile.</param>
public sealed record WallpaperSlot(string Id, RectD Area, int Index = 0, int Count = 1);

/// <summary>Image à dessiner dans une partie de la toile.</summary>
public sealed record WallpaperCell(RectD Area, string File);

/// <summary>Image à composer pour un écran : la partie <paramref name="View"/> d'une toile commune à toute la surface.</summary>
public sealed record WallpaperPlan(string MonitorId, int Width, int Height, RectD View, double CanvasWidth, double CanvasHeight, WallpaperSurface Surface, IReadOnlyList<WallpaperCell> Cells);

public static partial class WallpaperLogic
{
    /// <summary>Images plus grandes refusées : 400 Mo une fois décodées.</summary>
    public const long MaxPixels = 100_000_000;

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")] private static partial Regex ColorPattern();

    /// <summary>« #RRGGBB » → 0xRRGGBB ; noir si la forme est invalide.</summary>
    public static int Rgb(string? color) => color is not null && ColorPattern().IsMatch(color) ? int.Parse(color.AsSpan(1), NumberStyles.HexNumber) : 0;

    public static void Normalize(WallpaperConfig cfg, List<string> warnings)
    {
        cfg.Profiles ??= new();
        cfg.Triggers ??= new();
        cfg.Excluded = Paths(cfg.Excluded);
        cfg.NextHotkey = Hotkey.Parse(cfg.NextHotkey)?.ToString();
        cfg.Profiles.RemoveAll(p => p is null);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in cfg.Profiles.ToList())
        {
            p.Name ??= "";
            if (!names.Add(p.Name))
            {
                warnings.Add(L.F("Profil de fond d'écran « {0} » en double : ignoré.", p.Name));
                cfg.Profiles.Remove(p);
                continue;
            }
            p.Hotkey = Hotkey.Parse(p.Hotkey)?.ToString();
            p.Surfaces ??= new();
            p.Surfaces.RemoveAll(s => s is null);
            var seen = new HashSet<string>();
            bool others = false;
            foreach (var s in p.Surfaces.ToList())
            {
                s.Monitors ??= new();
                bool wasOthers = s.Monitors.Count == 0;
                int before = s.Monitors.Count;
                s.Monitors = s.Monitors.Where(m => !string.IsNullOrWhiteSpace(m) && seen.Add(m)).ToList();
                if (s.Monitors.Count != before || (wasOthers && others))
                    warnings.Add(L.F("Fond d'écran « {0} » : un écran était cité deux fois.", p.Name));
                // Une surface privée de tous ses écrans ne doit pas devenir celle des « autres écrans ».
                if (s.Monitors.Count == 0 && (!wasOthers || others)) { p.Surfaces.Remove(s); continue; }
                others |= wasOthers;
                s.Files = Paths(s.Files);
                s.Folders = Paths(s.Folders);
                s.Address = WallpaperOnline.Address(s.Address) ?? "";
                s.Colors = Clean(s.Colors);
                s.BackdropColors = Clean(s.BackdropColors);
                s.BezelMm = double.IsFinite(s.BezelMm) ? Math.Clamp(s.BezelMm, 0, 200) : 0;
                Clean(s.Slideshow ??= new());
                Clean(s.Framing ??= new());
                Clean(s.Adjust ??= new());
                if (!Enum.IsDefined(s.Source)) s.Source = WallpaperSource.Image;
                if (!Enum.IsDefined(s.Fit)) s.Fit = WallpaperFit.Fill;
                if (!Enum.IsDefined(s.Backdrop)) s.Backdrop = WallpaperBackdrop.Dominant;
            }
        }
        cfg.ActiveProfile ??= "";
        cfg.Triggers.RemoveAll(t =>
        {
            if (t is not null && cfg.Profiles.Any(p => p.Name == t.Profile) && WallpaperShow.IsValid(t)) return false;
            warnings.Add(L.T("Déclencheur de fond d'écran invalide : ignoré."));
            return true;
        });
    }

    private static List<string> Paths(List<string>? paths) =>
        paths?.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? new();

    private static void Clean(WallpaperSlideshow s)
    {
        s.Minutes = Math.Clamp(s.Minutes, 1, WallpaperSlideshow.MaxMinutes);
        if (WallpaperShow.Time(s.At) is null) s.At = "";
        s.MinWidth = Math.Clamp(s.MinWidth, 0, 20000);
        if (!Enum.IsDefined(s.Order)) s.Order = WallpaperOrder.Random;
    }

    private static void Clean(WallpaperFraming f)
    {
        f.Zoom = Math.Clamp(f.Zoom, 100, 400);
        (f.X, f.Y) = (Math.Clamp(f.X, -100, 100), Math.Clamp(f.Y, -100, 100));
        f.Rotate = (f.Rotate % 360 + 360) % 360;
    }

    private static void Clean(WallpaperAdjust a)
    {
        (a.Brightness, a.Contrast, a.Saturation) = (Math.Clamp(a.Brightness, -100, 100), Math.Clamp(a.Contrast, -100, 100), Math.Clamp(a.Saturation, -100, 100));
        (a.TintStrength, a.Blur, a.Darken) = (Math.Clamp(a.TintStrength, 0, 100), Math.Clamp(a.Blur, 0, 100), Math.Clamp(a.Darken, 0, 80));
        if (a.Tint is null || !ColorPattern().IsMatch(a.Tint)) a.Tint = new WallpaperAdjust().Tint;
        if (!Enum.IsDefined(a.Tone)) a.Tone = WallpaperTone.Normal;
    }

    // ── Import et export ──

    public static string Export(WallpaperProfile profile)
    {
        var copy = new WallpaperProfile { Name = profile.Name, Surfaces = profile.Surfaces.Select(s => s.For(s.Monitors)).ToList() }; // le raccourci reste propre à ce PC
        foreach (var s in copy.Surfaces) s.Address = ""; // refusée à l'import, et peut contenir un code d'accès
        return JsonSerializer.Serialize(copy, ConfigStore.Json);
    }

    [GeneratedRegex(@"^[A-Za-z]:\\")] private static partial Regex LocalPath();

    /// <summary>
    /// Lit un profil reçu d'ailleurs. Donnée non fiable : valeurs bornées, et chemins de ce PC seulement, car ouvrir un chemin
    /// réseau enverrait l'identité Windows de l'utilisateur à un serveur choisi par un autre. Aucune image en ligne non plus :
    /// se connecter est un choix de l'utilisateur, fait dans la page.
    /// </summary>
    public static WallpaperProfile? Import(string json)
    {
        if (json.Length > 1_000_000) return null;
        WallpaperProfile? profile;
        try { profile = JsonSerializer.Deserialize<WallpaperProfile>(json, ConfigStore.Json); }
        catch (JsonException) { return null; }
        if (profile?.Surfaces is null || profile.Surfaces.Count is 0 or > 100) return null;
        profile.Hotkey = null;
        profile.Name = profile.Name?.Trim() is { Length: > 0 } n ? n[..Math.Min(n.Length, 60)] : "1";
        Normalize(new() { Profiles = { profile } }, []);
        foreach (var s in profile.Surfaces)
        {
            s.Files.RemoveAll(f => !LocalPath().IsMatch(f));
            s.Folders.RemoveAll(f => !LocalPath().IsMatch(f));
            if (WallpaperOnline.IsOnline(s)) (s.Source, s.Files) = (WallpaperSource.Image, []);
            s.Address = "";
        }
        return profile.Surfaces.Count > 0 ? profile : null;
    }

    /// <summary>Nom libre : « Nuit », puis « Nuit 2 »…</summary>
    public static string FreeName(WallpaperConfig cfg, string name)
    {
        bool Taken(string n) => cfg.Profiles.Any(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
        if (!Taken(name)) return name;
        for (int i = 2; ; i++) if (!Taken($"{name} {i}")) return $"{name} {i}";
    }

    private static WallpaperColors Clean(WallpaperColors? c)
    {
        var def = new WallpaperColors();
        if (c is null) return def;
        if (c.From is null || !ColorPattern().IsMatch(c.From)) c.From = def.From;
        if (c.To is null || !ColorPattern().IsMatch(c.To)) c.To = def.To;
        c.Angle = (c.Angle % 360 + 360) % 360;
        return c;
    }

    // ── Affectation des écrans ──

    /// <summary>Surface qui s'applique à un écran ; null si aucune.</summary>
    public static WallpaperSurface? SurfaceOf(WallpaperProfile profile, string monitorId) =>
        profile.Surfaces.FirstOrDefault(s => s.Monitors.Contains(monitorId)) ?? profile.Surfaces.FirstOrDefault(s => s.Monitors.Count == 0);

    /// <summary>
    /// Donne le réglage <paramref name="model"/> aux écrans choisis : une seule image étendue, ou une image chacun. Choisis
    /// tous et sans étendre, il devient celui de tout écran, présent ou à venir.
    /// </summary>
    public static void Assign(WallpaperProfile profile, IReadOnlyCollection<string> chosen, IReadOnlyCollection<string> present, WallpaperSurface model, bool extend)
    {
        if (chosen.Count == 0) return;
        model = model.For([]);
        foreach (var s in profile.Surfaces.Where(s => s.Monitors.Count > 0).ToList())
        {
            s.Monitors.RemoveAll(chosen.Contains);
            if (s.Monitors.Count == 0) profile.Surfaces.Remove(s);
        }
        if (extend && chosen.Count > 1) profile.Surfaces.Add(model.For(chosen));
        else if (present.All(chosen.Contains))
        {
            profile.Surfaces.RemoveAll(s => s.Monitors.Count == 0);
            profile.Surfaces.Add(model);
        }
        else profile.Surfaces.AddRange(chosen.Select(id => model.For([id])));
    }

    /// <summary>Profil de départ : ce que Windows affiche déjà, pour qu'activer la fonction ne change rien à l'écran.</summary>
    /// <param name="images">Image de chaque écran, l'écran principal en premier ; vide = aucune.</param>
    public static WallpaperProfile FromCurrent(IReadOnlyList<(string Id, string File)> images, WallpaperFit fit, bool span, int color)
    {
        var rgb = "#" + (color & 0xFFFFFF).ToString("X6");
        WallpaperSurface Make(string file, params string[] ids) => new()
        {
            Monitors = ids.ToList(), File = file, Fit = fit, Source = file.Length > 0 ? WallpaperSource.Image : WallpaperSource.Color,
            Colors = new() { From = rgb }, Backdrop = WallpaperBackdrop.Color, BackdropColors = new() { From = rgb },
        };
        var main = images.Count > 0 ? images[0].File : "";
        var profile = new WallpaperProfile { Name = "1", Surfaces = { Make(main) } };
        if (span && images.Count > 1) profile.Surfaces.Add(Make(main, images.Select(i => i.Id).ToArray()));
        else profile.Surfaces.AddRange(images.Where(i => i.File != main).Select(i => Make(i.File, i.Id)));
        return profile;
    }

    // ── Géométrie ──

    /// <summary>Écrans traités ensemble : un groupe étendu, sinon chaque écran.</summary>
    private static IEnumerable<(WallpaperSurface Surface, List<WallpaperScreen> Members)> Groups(WallpaperProfile profile, IReadOnlyList<WallpaperScreen> screens) =>
        screens.Select(s => (Screen: s, Surface: SurfaceOf(profile, s.Id))).Where(x => x.Surface is not null)
            .GroupBy(x => x.Surface!.Monitors.Count > 1 && !x.Surface.PerZone ? (object)x.Surface : x.Screen)
            .Select(g => (g.First().Surface!, g.Select(x => x.Screen).ToList()));

    private static List<WallpaperSlot> SlotsOf(WallpaperSurface surface, List<WallpaperScreen> members, double width, double height)
    {
        var id = members[0].Id;
        if (!surface.PerZone) return [new(surface.Monitors.Count > 1 ? string.Join("|", surface.Monitors) : id, new(0, 0, width, height))];
        var (o, zones) = (members[0].Bounds, members[0].Zones is { Count: > 0 } z ? z : [members[0].Bounds]);
        return zones.Select((r, i) => new WallpaperSlot($"{id}#{i}", new(r.Left - o.Left, r.Top - o.Top, r.Width, r.Height), i, zones.Count)).ToList();
    }

    /// <summary>La source donne une image, et non une couleur ou un dégradé.</summary>
    public static bool HasImage(WallpaperSurface s) => s.Source is not (WallpaperSource.Color or WallpaperSource.Gradient);

    /// <summary>Emplacements d'images des écrans présents ; aucun pour une couleur ou un dégradé.</summary>
    public static IReadOnlyList<(WallpaperSurface Surface, WallpaperSlot Slot)> Slots(WallpaperProfile profile, IReadOnlyList<WallpaperScreen> screens) =>
        Groups(profile, screens).Where(g => HasImage(g.Surface)).SelectMany(g =>
        {
            var (w, h, _) = Canvas(g.Members, g.Surface.PhysicalSize, g.Surface.BezelMm);
            return SlotsOf(g.Surface, g.Members, w, h).Select(s => (g.Surface, s));
        }).ToList();

    /// <summary>La source a plus d'images que d'emplacements : elles défilent.</summary>
    public static bool Rotates(WallpaperSurface s, WallpaperSlot slot) =>
        s.Source == WallpaperSource.Folder || (s.Source == WallpaperSource.Image && s.Files.Count > (s.PerZone ? slot.Count : 1));

    /// <summary>Image d'un emplacement dont les images ne défilent pas : la zone n° i reçoit l'image i, en boucle.</summary>
    public static string Fixed(WallpaperSurface s, WallpaperSlot slot) => s.Source != WallpaperSource.Image || s.Files.Count == 0 ? "" : s.Files[s.PerZone ? slot.Index % s.Files.Count : 0];

    /// <param name="image">Image d'un emplacement ; null : l'écran est laissé de côté.</param>
    public static IReadOnlyList<WallpaperPlan> Plan(WallpaperProfile profile, IReadOnlyList<WallpaperScreen> screens, Func<WallpaperSurface, WallpaperSlot, string?>? image = null)
    {
        var plans = new List<WallpaperPlan>();
        foreach (var (surface, members) in Groups(profile, screens))
        {
            var (width, height, views) = Canvas(members, surface.PhysicalSize, surface.BezelMm);
            var cells = new List<WallpaperCell>();
            if (HasImage(surface))
            {
                var files = SlotsOf(surface, members, width, height).Select(s => (s.Area, File: (image ?? Fixed)(surface, s))).ToList();
                if (files.Any(f => f.File is null)) continue;
                cells.AddRange(files.Select(f => new WallpaperCell(f.Area, f.File!)));
            }
            var look = surface.Look();
            plans.AddRange(members.Select((m, i) => new WallpaperPlan(m.Id, m.Bounds.Width, m.Bounds.Height, views[i], width, height, look, cells)));
        }
        return plans;
    }

    public static bool KnowsPhysicalSize(IEnumerable<WallpaperScreen> screens) => screens.All(s => s.MmWidth > 0 && s.MmHeight > 0);

    /// <summary>Pixels par millimètre. L'EDID décrit l'écran couché : ses côtés s'échangent quand il est pivoté.</summary>
    private static double Density(WallpaperScreen s)
    {
        if (s.MmWidth <= 0 || s.MmHeight <= 0) return s.Dpi / 25.4;
        bool turned = s.Bounds.Width > s.Bounds.Height != s.MmWidth > s.MmHeight;
        return s.Bounds.Width / (double)(turned ? s.MmHeight : s.MmWidth);
    }

    /// <summary>
    /// Toile commune à des écrans et place de chacun, en pixels du premier. Les écrans qui se touchent sont recalés de
    /// proche en proche : le milieu de leur bord commun coïncide, les bords d'écran les écartent.
    /// </summary>
    public static (double Width, double Height, IReadOnlyList<RectD> Views) Canvas(IReadOnlyList<WallpaperScreen> screens, bool physical, double bezelMm)
    {
        physical &= KnowsPhysicalSize(screens);
        double unit = Density(screens[0]), bezel = bezelMm * unit;
        var scale = screens.Select(s => physical ? unit / Density(s) : 1).ToArray();
        var views = new RectD?[screens.Count];
        RectD At(int i, double x, double y) => new(x, y, screens[i].Bounds.Width * scale[i], screens[i].Bounds.Height * scale[i]);
        views[0] = At(0, 0, 0);
        var queue = new Queue<int>([0]);
        while (queue.TryDequeue(out int c))
        {
            var (a, va) = (screens[c].Bounds, views[c]!.Value);
            for (int i = 0; i < screens.Count; i++)
            {
                if (views[i] is not null) continue;
                var b = screens[i].Bounds;
                int top = Math.Max(a.Top, b.Top), bottom = Math.Min(a.Bottom, b.Bottom), left = Math.Max(a.Left, b.Left), right = Math.Min(a.Right, b.Right);
                double midY = (top + bottom) / 2.0, midX = (left + right) / 2.0;
                double y = va.Y + (midY - a.Top) * scale[c] - (midY - b.Top) * scale[i], x = va.X + (midX - a.Left) * scale[c] - (midX - b.Left) * scale[i];
                if (b.Left == a.Right && bottom > top) views[i] = At(i, va.Right + bezel, y);
                else if (b.Right == a.Left && bottom > top) views[i] = At(i, va.X - bezel - b.Width * scale[i], y);
                else if (b.Top == a.Bottom && right > left) views[i] = At(i, x, va.Bottom + bezel);
                else if (b.Bottom == a.Top && right > left) views[i] = At(i, x, va.Y - bezel - b.Height * scale[i]);
                else continue;
                queue.Enqueue(i);
            }
        }
        for (int i = 0; i < screens.Count; i++) // écran qui n'en touche aucun autre du groupe
            views[i] ??= At(i, screens[i].Bounds.Left - screens[0].Bounds.Left, screens[i].Bounds.Top - screens[0].Bounds.Top);
        double minX = views.Min(v => v!.Value.X), minY = views.Min(v => v!.Value.Y);
        return (views.Max(v => v!.Value.Right) - minX, views.Max(v => v!.Value.Bottom) - minY,
            views.Select(v => v!.Value with { X = v.Value.X - minX, Y = v.Value.Y - minY }).ToList());
    }

    /// <summary>
    /// Place de l'image sur la toile, avant sa rotation autour de son centre ; en mosaïque, celle du premier carreau. Pivotée,
    /// l'image remplit encore (« Remplir ») ou tient encore entière (« Image entière »).
    /// </summary>
    public static RectD Place(WallpaperFit fit, double imageWidth, double imageHeight, double width, double height, WallpaperFraming? framing = null)
    {
        var f = framing ?? new();
        double zoom = f.Zoom / 100.0, dx = width * f.X / 100, dy = height * f.Y / 100;
        if (fit == WallpaperFit.Tile) return new(dx, dy, imageWidth * zoom, imageHeight * zoom);
        double angle = f.Rotate * Math.PI / 180, cos = Math.Abs(Math.Cos(angle)), sin = Math.Abs(Math.Sin(angle)), w, h;
        if (fit == WallpaperFit.Stretch) (w, h) = sin > cos ? (height, width) : (width, height);
        else
        {
            double s = fit switch
            {
                WallpaperFit.Fill => Math.Max((width * cos + height * sin) / imageWidth, (width * sin + height * cos) / imageHeight),
                WallpaperFit.Fit => Math.Min(width / (imageWidth * cos + imageHeight * sin), height / (imageWidth * sin + imageHeight * cos)),
                _ => 1,
            };
            (w, h) = (imageWidth * s, imageHeight * s);
        }
        (w, h) = (w * zoom, h * zoom);
        return new((width - w) / 2 + dx, (height - h) / 2 + dy, w, h);
    }

    // ── Couleurs ──

    /// <summary>
    /// Matrice 5 × 5 des réglages de couleur, au format GDI+ ([r v b a 1] × matrice, valeurs de 0 à 1) ; null si tout est neutre.
    /// </summary>
    public static float[][]? Matrix(WallpaperAdjust a)
    {
        const double R = 0.299, G = 0.587, B = 0.114; // luminance
        double[,] m = Linear(1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0);
        bool neutral = true;
        void Then(double[,] next)
        {
            var result = new double[5, 5];
            for (int i = 0; i < 5; i++) for (int j = 0; j < 5; j++) for (int k = 0; k < 5; k++) result[i, j] += m[i, k] * next[k, j];
            (m, neutral) = (result, false);
        }
        void Saturate(double s) => Then(Linear(R * (1 - s) + s, R * (1 - s), R * (1 - s), G * (1 - s), G * (1 - s) + s, G * (1 - s), B * (1 - s), B * (1 - s), B * (1 - s) + s, 0, 0, 0));
        if (a.Tone == WallpaperTone.Gray) Saturate(0);
        if (a.Tone == WallpaperTone.Sepia) Then(Linear(0.393, 0.349, 0.272, 0.769, 0.686, 0.534, 0.189, 0.168, 0.131, 0, 0, 0));
        if (a.Tone == WallpaperTone.Invert) Then(Linear(-1, 0, 0, 0, -1, 0, 0, 0, -1, 1, 1, 1));
        if (a.Saturation != 0) Saturate(1 + a.Saturation / 100.0);
        if (a.Contrast != 0)
        {
            double c = 1 + a.Contrast / (a.Contrast > 0 ? 50.0 : 100.0), t = (1 - c) / 2;
            Then(Linear(c, 0, 0, 0, c, 0, 0, 0, c, t, t, t));
        }
        if (a.Brightness != 0) { double b = a.Brightness / 100.0; Then(Linear(1, 0, 0, 0, 1, 0, 0, 0, 1, b, b, b)); }
        if (a.TintStrength > 0)
        {
            int rgb = Rgb(a.Tint);
            double s = a.TintStrength / 100.0, r = (rgb >> 16 & 255) / 255.0 * s, g = (rgb >> 8 & 255) / 255.0 * s, b = (rgb & 255) / 255.0 * s, k = 1 - s;
            Then(Linear(R * r + k, R * g, R * b, G * r, G * g + k, G * b, B * r, B * g, B * b + k, 0, 0, 0));
        }
        return neutral ? null : Enumerable.Range(0, 5).Select(i => Enumerable.Range(0, 5).Select(j => (float)m[i, j]).ToArray()).ToArray();
    }

    private static double[,] Linear(double rr, double rg, double rb, double gr, double gg, double gb, double br, double bg, double bb, double tr, double tg, double tb) =>
        new[,] { { rr, rg, rb, 0, 0 }, { gr, gg, gb, 0, 0 }, { br, bg, bb, 0, 0 }, { 0, 0, 0, 1, 0 }, { tr, tg, tb, 0, 1 } };

    /// <summary>Applique la matrice à une couleur 0xRRGGBB.</summary>
    public static int Adjust(float[][]? m, int rgb)
    {
        if (m is null) return rgb;
        double r = (rgb >> 16 & 255) / 255.0, g = (rgb >> 8 & 255) / 255.0, b = (rgb & 255) / 255.0;
        int To(int j) => (int)Math.Round(Math.Clamp(r * m[0][j] + g * m[1][j] + b * m[2][j] + m[4][j], 0, 1) * 255);
        return To(0) << 16 | To(1) << 8 | To(2);
    }

    /// <summary>Largeur à laquelle réduire l'image avant de la redessiner agrandie : c'est ainsi qu'elle est floutée.</summary>
    public static int BlurWidth(int blur, double drawnWidth) =>
        (int)Math.Max(24, drawnWidth / (1 + blur / 100.0 * (blur / 100.0) * Math.Max(0, drawnWidth / 24 - 1)));

    /// <summary>Couleur la plus présente, à partir d'une réduction de l'image (0xAARRGGBB).</summary>
    public static int Dominant(ReadOnlySpan<int> pixels)
    {
        var sums = new Dictionary<int, (int N, int R, int G, int B)>();
        foreach (int p in pixels)
        {
            if ((p >> 24 & 255) < 128) continue;
            int r = p >> 16 & 255, g = p >> 8 & 255, b = p & 255, key = (r >> 5) << 6 | (g >> 5) << 3 | b >> 5;
            var s = sums.GetValueOrDefault(key);
            sums[key] = (s.N + 1, s.R + r, s.G + g, s.B + b);
        }
        if (sums.Count == 0) return 0;
        var m = sums.Values.MaxBy(s => s.N);
        return m.R / m.N << 16 | m.G / m.N << 8 | m.B / m.N;
    }
}
