using System.Text.Json.Serialization;

namespace SplitScreen.Core;

/// <summary>Rectangle normalisé (0..1) relatif à la zone de travail d'un moniteur.</summary>
public sealed record NormRect(double X, double Y, double W, double H)
{
    [JsonIgnore] public double Right => X + W;
    [JsonIgnore] public double Bottom => Y + H;
}

/// <summary>Disposition : liste ordonnée de zones (la zone n°1 est la première).</summary>
public sealed record LayoutDefinition(string Id, string Name, IReadOnlyList<NormRect> Zones)
{
    /// <summary>Identifiant réservé : moniteur sans découpage.</summary>
    public const string FullId = "full";

    [JsonIgnore] public bool IsFull => Zones.Count <= 1 && (Zones.Count == 0 || IsWhole(Zones[0]));

    private static bool IsWhole(NormRect r) => r.X <= 1e-9 && r.Y <= 1e-9 && r.Right >= 1 - 1e-9 && r.Bottom >= 1 - 1e-9;

    /// <summary>Contrôle de validité : zones non vides, dans [0,1], sans chevauchement.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (Zones.Count == 0) errors.Add(L.T("aucune zone"));
        for (int i = 0; i < Zones.Count; i++)
        {
            var z = Zones[i];
            if (z.W <= 0 || z.H <= 0) errors.Add(L.F("zone {0} vide", i + 1));
            if (z.X < -1e-9 || z.Y < -1e-9 || z.Right > 1 + 1e-9 || z.Bottom > 1 + 1e-9) errors.Add(L.F("zone {0} hors limites", i + 1));
            for (int j = i + 1; j < Zones.Count; j++)
            {
                var o = Zones[j];
                double ix = Math.Min(z.Right, o.Right) - Math.Max(z.X, o.X);
                double iy = Math.Min(z.Bottom, o.Bottom) - Math.Max(z.Y, o.Y);
                if (ix > 1e-6 && iy > 1e-6) errors.Add(L.F("zones {0} et {1} se chevauchent", i + 1, j + 1));
            }
        }
        return errors;
    }
}

public static class LayoutTemplates
{
    public static LayoutDefinition Full { get; } = new(LayoutDefinition.FullId, L.T("Écran entier"), [new NormRect(0, 0, 1, 1)]);

    public static IReadOnlyList<LayoutDefinition> All { get; } =
    [
        Full,
        Columns("cols2", L.T("2 colonnes"), 2),
        Columns("cols3", L.T("3 colonnes"), 3),
        Grid("grid2x2", L.T("4 quarts (2×2)"), 2, 2),
        Rows("rows2", L.T("2 lignes"), 2),
        new("main-stack", L.T("1 principale + 2 empilées"),
            [new NormRect(0, 0, 0.6, 1), new NormRect(0.6, 0, 0.4, 0.5), new NormRect(0.6, 0.5, 0.4, 0.5)]),
        new("center", L.T("Centrale large (25/50/25)"),
            [new NormRect(0, 0, 0.25, 1), new NormRect(0.25, 0, 0.5, 1), new NormRect(0.75, 0, 0.25, 1)]),
        Grid("grid3x2", L.T("6 zones (3×2)"), 3, 2),
    ];

    public static LayoutDefinition? Find(string id) => All.FirstOrDefault(l => l.Id == id);

    public static LayoutDefinition Columns(string id, string name, int n) =>
        new(id, name, Enumerable.Range(0, n).Select(i => new NormRect((double)i / n, 0, 1.0 / n, 1)).ToArray());

    public static LayoutDefinition Rows(string id, string name, int n) =>
        new(id, name, Enumerable.Range(0, n).Select(i => new NormRect(0, (double)i / n, 1, 1.0 / n)).ToArray());

    /// <summary>Grille <paramref name="cols"/> × <paramref name="rows"/>, numérotée ligne par ligne.</summary>
    public static LayoutDefinition Grid(string id, string name, int cols, int rows)
    {
        var zones = new List<NormRect>();
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                zones.Add(new NormRect((double)c / cols, (double)r / rows, 1.0 / cols, 1.0 / rows));
        return new(id, name, zones);
    }
}

public static class ZoneCalculator
{
    /// <summary>
    /// Convertit les zones normalisées en pixels. Les bords partagés sont arrondis de façon identique,
    /// puis chaque zone est rentrée de <paramref name="gapPx"/>/2 (bords internes) ou <paramref name="gapPx"/> (bords externes),
    /// ce qui donne des marges uniformes partout.
    /// </summary>
    public static IReadOnlyList<RectI> ToPixels(LayoutDefinition layout, RectI workArea, int gapPx)
    {
        gapPx = Math.Max(0, gapPx);
        int half = gapPx / 2, rest = gapPx - half;
        var result = new RectI[layout.Zones.Count];
        for (int i = 0; i < layout.Zones.Count; i++)
        {
            var z = layout.Zones[i];
            int l = Edge(workArea.Left, workArea.Width, z.X);
            int t = Edge(workArea.Top, workArea.Height, z.Y);
            int r = Edge(workArea.Left, workArea.Width, z.Right);
            int b = Edge(workArea.Top, workArea.Height, z.Bottom);
            l += IsOuter(z.X) ? gapPx : rest;
            t += IsOuter(z.Y) ? gapPx : rest;
            r -= IsOuter(1 - z.Right) ? gapPx : half;
            b -= IsOuter(1 - z.Bottom) ? gapPx : half;
            // Ne jamais produire de zone vide, même avec une marge absurde.
            if (r - l < 1) { int c = (l + r) / 2; l = c; r = c + 1; }
            if (b - t < 1) { int c = (t + b) / 2; t = c; b = c + 1; }
            result[i] = new RectI(l, t, r, b);
        }
        return result;
    }

    private static int Edge(int origin, int size, double frac) => origin + (int)Math.Round(size * frac, MidpointRounding.AwayFromZero);

    private static bool IsOuter(double distanceToBorder) => distanceToBorder <= 1e-6;

    /// <summary>Marge mise à l'échelle du DPI du moniteur (la configuration est exprimée à 96 ppp).</summary>
    public static int ScaleGap(int gapAt96, int dpi) => (int)Math.Round(gapAt96 * dpi / 96.0, MidpointRounding.AwayFromZero);
}
