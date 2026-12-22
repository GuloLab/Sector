using System.Globalization;

namespace SplitScreen.Core;

public enum WallpaperWhen { Displays, Theme, Time, Workspace }

/// <summary>Choisit un profil quand l'état du PC change.</summary>
public sealed class WallpaperTrigger
{
    public WallpaperWhen When { get; set; }
    /// <summary>Clé de configuration d'écrans, « Dark » ou « Light », « HH:mm-HH:mm », ou nom d'un espace de travail.</summary>
    public string Value { get; set; } = "";
    public string Profile { get; set; } = "";
}

/// <summary>État du PC comparé aux déclencheurs. <paramref name="Workspace"/> : dernier espace restauré.</summary>
public sealed record WallpaperMoment(string Displays, bool Dark, TimeOnly Time, string? Workspace);

/// <summary>Image candidate d'un diaporama.</summary>
public sealed record WallpaperFile(string Path, DateTime Date);

/// <summary>Où en est un diaporama : la dernière image prise dans l'ordre courant.</summary>
public sealed class WallpaperCursor
{
    public WallpaperOrder Order { get; set; }
    public int Seed { get; set; }
    public string Key { get; set; } = "";
}

/// <summary>Diaporama et déclencheurs : fonctions pures, l'heure et le hasard sont des paramètres.</summary>
public static class WallpaperShow
{
    public static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic", ".avif"];

    // ── Ordre des images ──

    /// <summary>Clé de tri. Mélangé : une empreinte du nom, si bien qu'une image ajoutée en cours de route prend place sans rien déranger.</summary>
    private static string Key(WallpaperFile f, int index, bool listed, WallpaperOrder order, int seed) => order switch
    {
        WallpaperOrder.Random => Hash(f.Path, seed).ToString("x16") + f.Path,
        WallpaperOrder.Date => (DateTime.MaxValue.Ticks - f.Date.Ticks).ToString("d19") + f.Path, // la plus récente d'abord
        _ => listed ? index.ToString("d9") : Path.GetFileName(f.Path).ToUpperInvariant() + "\0" + f.Path,
    };

    private static ulong Hash(string text, int seed)
    {
        ulong h = 14695981039346656037 ^ (uint)seed;
        foreach (char c in text) h = (h ^ char.ToUpperInvariant(c)) * 1099511628211;
        h = (h ^ h >> 33) * 0xff51afd7ed558ccd;
        return (h ^ h >> 33) * 0xc4ceb9fe1a85ec53;
    }

    /// <summary>
    /// Image suivante de chaque emplacement. Toutes passent avant qu'une seule ne revienne ; deux emplacements n'ont la même que
    /// s'il n'y en a pas assez. Un emplacement manque au résultat si aucune image n'est utilisable.
    /// </summary>
    /// <param name="current">Images affichées.</param>
    /// <param name="cursors">Avancement, par orientation ; mis à jour.</param>
    /// <param name="size">Taille d'une image, null si elle est illisible. Appelée seulement sur les images envisagées.</param>
    public static Dictionary<string, string> Next(WallpaperSurface surface, IReadOnlyList<WallpaperSlot> slots, IReadOnlyDictionary<string, string> current,
        IReadOnlyList<WallpaperFile> pool, IDictionary<string, WallpaperCursor> cursors, Func<string, (int Width, int Height)?> size, Func<int> seed)
    {
        var show = surface.Slideshow;
        bool folder = surface.Source == WallpaperSource.Folder;
        var picked = new Dictionary<string, string>();
        foreach (var shape in slots.GroupBy(s => !folder || !show.MatchOrientation ? "" : s.Area.W >= s.Area.H ? "L" : "P"))
        {
            List<(string Key, string Path)> Sort(int with) =>
                pool.Select((f, i) => (Key(f, i, !folder, show.Order, with), f.Path)).OrderBy(x => x.Item1, StringComparer.Ordinal).ToList();
            bool known = cursors.TryGetValue(shape.Key, out var cursor) && cursor.Order == show.Order;
            if (!known) cursor = new() { Order = show.Order, Seed = seed() };
            var sorted = Sort(cursor!.Seed);
            // Ordre choisi en cours de route : reprendre après l'image affichée.
            if (!known && show.Order != WallpaperOrder.Random && current.GetValueOrDefault(shape.First().Id) is { } from)
                cursor.Key = sorted.FirstOrDefault(x => x.Path == from).Key ?? "";
            bool again = false;

            string? Take(Func<string, (int Width, int Height), bool> suits)
            {
                bool Try((string Key, string Path) x)
                {
                    if (size(x.Path) is not { } s || (folder && s.Width < show.MinWidth) || !suits(x.Path, s)) return false;
                    cursor.Key = x.Key;
                    return true;
                }
                foreach (var x in sorted.Where(x => string.CompareOrdinal(x.Key, cursor.Key) > 0)) if (Try(x)) return x.Path;
                if (show.Order == WallpaperOrder.Random && !again) { again = true; sorted = Sort(cursor.Seed = seed()); } // tour terminé
                foreach (var x in sorted) if (Try(x)) return x.Path;
                return null;
            }

            bool Fits((int Width, int Height) s) => shape.Key switch { "L" => s.Width >= s.Height, "P" => s.Height >= s.Width, _ => true };
            foreach (var slot in shape)
            {
                var own = current.GetValueOrDefault(slot.Id);
                var file = Take((f, s) => Fits(s) && f != own && !picked.ContainsValue(f)) ?? Take((f, s) => Fits(s) && f != own) ?? Take((_, s) => Fits(s))
                           ?? Take((f, _) => f != own) ?? Take((_, _) => true);
                if (file is null) break;
                picked[slot.Id] = file;
            }
            cursors[shape.Key] = cursor;
        }
        return picked;
    }

    /// <summary>L'image vient-elle de cette source ? Sans lire le disque.</summary>
    /// <param name="pictures">Dossier utilisé quand la surface n'en cite aucun.</param>
    public static bool Belongs(WallpaperSurface s, string file, string pictures)
    {
        if (s.Source == WallpaperSource.Image) return s.Files.Contains(file, StringComparer.OrdinalIgnoreCase);
        var folder = Path.GetDirectoryName(file) ?? "";
        return s.Source == WallpaperSource.Folder && FoldersOf(s, pictures).Any(f =>
        {
            f = Path.TrimEndingDirectorySeparator(f);
            return folder.Equals(f, StringComparison.OrdinalIgnoreCase)
                || (s.Subfolders && file.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        });
    }

    public static IReadOnlyList<string> FoldersOf(WallpaperSurface s, string pictures) => s.Folders.Count > 0 ? s.Folders : [pictures];

    // ── Échéances ──

    public static TimeOnly? Time(string? text) =>
        TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    /// <summary>Prochain changement d'une image affichée depuis <paramref name="since"/>.</summary>
    public static DateTimeOffset Due(WallpaperSlideshow s, DateTimeOffset since, TimeZoneInfo zone) =>
        Time(s.At) is { } at ? NextAt(at, since, zone) : since.AddMinutes(s.Minutes);

    /// <summary>
    /// Prochaine fois où l'horloge murale indique cette heure. Une heure sautée au printemps est reportée d'autant ; une heure
    /// doublée en automne ne compte qu'une fois.
    /// </summary>
    public static DateTimeOffset NextAt(TimeOnly at, DateTimeOffset after, TimeZoneInfo zone)
    {
        for (var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(after, zone).DateTime); ; day = day.AddDays(1))
        {
            var wall = day.ToDateTime(at);
            var t = new DateTimeOffset(wall, zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max() : zone.GetUtcOffset(wall));
            if (t > after) return t;
        }
    }

    // ── Déclencheurs ──

    private static (TimeOnly From, TimeOnly To)? Range(string value) =>
        value?.Split('-') is [var a, var b] && Time(a) is { } from && Time(b) is { } to && from != to ? (from, to) : null;

    public static bool IsValid(WallpaperTrigger t) => t.When switch
    {
        WallpaperWhen.Theme => t.Value is "Dark" or "Light",
        WallpaperWhen.Time => Range(t.Value) is not null,
        WallpaperWhen.Displays or WallpaperWhen.Workspace => !string.IsNullOrEmpty(t.Value),
        _ => false,
    };

    public static bool Matches(WallpaperTrigger t, WallpaperMoment m) => t.When switch
    {
        WallpaperWhen.Displays => t.Value == m.Displays,
        WallpaperWhen.Theme => t.Value == (m.Dark ? "Dark" : "Light"),
        WallpaperWhen.Time => Range(t.Value) is var (from, to) && m.Time.IsBetween(from, to), // passe minuit si besoin
        _ => t.Value.Equals(m.Workspace, StringComparison.OrdinalIgnoreCase),
    };

    /// <summary>Profil du premier déclencheur qui correspond, null si aucun.</summary>
    public static string? Choose(IEnumerable<WallpaperTrigger> triggers, WallpaperMoment m) => triggers.FirstOrDefault(t => Matches(t, m))?.Profile;

    /// <summary>Ce qui, en changeant, fait réévaluer les déclencheurs : l'heure ne compte que par les plages qu'elle ouvre ou ferme.</summary>
    public static string Signature(IEnumerable<WallpaperTrigger> triggers, WallpaperMoment m) =>
        $"{m.Displays}\n{m.Dark}\n{m.Workspace}\n{string.Concat(triggers.Where(t => t.When == WallpaperWhen.Time).Select(t => Matches(t, m) ? '1' : '0'))}";

    /// <summary>Prochain début ou fin de plage horaire.</summary>
    public static DateTimeOffset? NextBoundary(IEnumerable<WallpaperTrigger> triggers, DateTimeOffset now, TimeZoneInfo zone) =>
        triggers.Where(t => t.When == WallpaperWhen.Time).Select(t => Range(t.Value)).OfType<(TimeOnly From, TimeOnly To)>()
            .SelectMany(r => new[] { r.From, r.To }).Select(t => (DateTimeOffset?)NextAt(t, now, zone)).Min();
}
