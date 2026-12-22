using System.Globalization;
using System.Text.RegularExpressions;

namespace SplitScreen.Core;

public enum WallpaperFit { Fill, Fit, Stretch, Center, Tile }
public enum WallpaperSource { Image, Color, Gradient }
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

/// <summary>Une image et l'endroit où elle s'affiche.</summary>
public sealed class WallpaperSurface
{
    /// <summary>Un écran : image propre. Plusieurs : image étendue sur le groupe. Vide : chaque écran cité nulle part ailleurs.</summary>
    public List<string> Monitors { get; set; } = new();
    public WallpaperSource Source { get; set; } = WallpaperSource.Image;
    public string File { get; set; } = "";
    public WallpaperColors Colors { get; set; } = new();
    public WallpaperFit Fit { get; set; } = WallpaperFit.Fill;
    public WallpaperBackdrop Backdrop { get; set; } = WallpaperBackdrop.Dominant;
    public WallpaperColors BackdropColors { get; set; } = new();
    /// <summary>Image étendue : largeur des bords entre deux écrans voisins ; la partie cachée n'est pas affichée.</summary>
    public double BezelMm { get; set; }
    /// <summary>Image étendue : même échelle réelle sur des écrans de densités différentes.</summary>
    public bool PhysicalSize { get; set; }

    public WallpaperSurface For(IEnumerable<string> monitors)
    {
        var copy = (WallpaperSurface)MemberwiseClone();
        copy.Monitors = monitors.ToList();
        copy.Colors = new() { From = Colors.From, To = Colors.To, Angle = Colors.Angle };
        copy.BackdropColors = new() { From = BackdropColors.From, To = BackdropColors.To, Angle = BackdropColors.Angle };
        return copy;
    }
}

public sealed class WallpaperProfile
{
    public string Name { get; set; } = "";
    public List<WallpaperSurface> Surfaces { get; set; } = new();
}

/// <summary>Clé « wallpaper » de config.json.</summary>
public sealed class WallpaperConfig
{
    /// <summary>Faux : SplitScreen ne lit ni n'écrit aucun fond d'écran.</summary>
    public bool Enabled { get; set; }
    public string ActiveProfile { get; set; } = "";
    public List<WallpaperProfile> Profiles { get; set; } = new();

    public WallpaperProfile? Active() => Profiles.FirstOrDefault(p => p.Name == ActiveProfile) ?? Profiles.FirstOrDefault();
}

public readonly record struct RectD(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;
}

/// <summary>Écran vu par la composition ; taille physique nulle si elle est inconnue.</summary>
public sealed record WallpaperScreen(string Id, RectI Bounds, int Dpi, int MmWidth = 0, int MmHeight = 0);

/// <summary>Image à composer pour un écran : la partie <paramref name="View"/> d'une toile commune à toute la surface.</summary>
public sealed record WallpaperPlan(string MonitorId, int Width, int Height, RectD View, double CanvasWidth, double CanvasHeight, WallpaperSurface Surface);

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
                s.File ??= "";
                s.Colors = Clean(s.Colors);
                s.BackdropColors = Clean(s.BackdropColors);
                s.BezelMm = double.IsFinite(s.BezelMm) ? Math.Clamp(s.BezelMm, 0, 200) : 0;
                if (!Enum.IsDefined(s.Source)) s.Source = WallpaperSource.Image;
                if (!Enum.IsDefined(s.Fit)) s.Fit = WallpaperFit.Fill;
                if (!Enum.IsDefined(s.Backdrop)) s.Backdrop = WallpaperBackdrop.Dominant;
            }
        }
        cfg.ActiveProfile ??= "";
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

    public static IReadOnlyList<WallpaperPlan> Plan(WallpaperProfile profile, IReadOnlyList<WallpaperScreen> screens)
    {
        var plans = new List<WallpaperPlan>();
        foreach (var group in screens.Select(s => (Screen: s, Surface: SurfaceOf(profile, s.Id))).Where(x => x.Surface is not null)
                     .GroupBy(x => x.Surface!.Monitors.Count > 0 ? (object)x.Surface : x.Screen))
        {
            var surface = group.First().Surface!;
            var members = group.Select(x => x.Screen).ToList();
            var (width, height, views) = Canvas(members, surface.PhysicalSize, surface.BezelMm);
            plans.AddRange(members.Select((m, i) => new WallpaperPlan(m.Id, m.Bounds.Width, m.Bounds.Height, views[i], width, height, surface)));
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

    /// <summary>Place de l'image sur la toile ; en mosaïque, celle du premier carreau.</summary>
    public static RectD Place(WallpaperFit fit, double imageWidth, double imageHeight, double width, double height)
    {
        if (fit == WallpaperFit.Stretch) return new(0, 0, width, height);
        if (fit == WallpaperFit.Tile) return new(0, 0, imageWidth, imageHeight);
        double sx = width / imageWidth, sy = height / imageHeight;
        double s = fit switch { WallpaperFit.Fill => Math.Max(sx, sy), WallpaperFit.Fit => Math.Min(sx, sy), _ => 1 };
        return new((width - imageWidth * s) / 2, (height - imageHeight * s) / 2, imageWidth * s, imageHeight * s);
    }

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
