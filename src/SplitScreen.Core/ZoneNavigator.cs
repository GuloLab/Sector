namespace SplitScreen.Core;

/// <summary>Zone repérée globalement : moniteur + index de zone + rectangle en pixels.</summary>
public readonly record struct ZoneRef(string MonitorId, int Index, RectI Rect);

public static class ZoneNavigator
{
    /// <summary>Zone qui recouvre le plus le rectangle ; à défaut, la plus proche de son centre.</summary>
    public static int MajorityZone(IReadOnlyList<RectI> zones, RectI rect)
    {
        if (zones.Count == 0) return -1;
        int best = -1; long bestArea = 0;
        for (int i = 0; i < zones.Count; i++)
        {
            long a = zones[i].Intersect(rect).Area;
            if (a > bestArea) { bestArea = a; best = i; }
        }
        return best >= 0 ? best : NearestZone(zones, rect.CenterX, rect.CenterY);
    }

    /// <summary>Zone contenant le point ; à défaut (marge entre zones), la plus proche.</summary>
    public static int ZoneAt(IReadOnlyList<RectI> zones, int x, int y)
    {
        for (int i = 0; i < zones.Count; i++)
            if (zones[i].Contains(x, y)) return i;
        return NearestZone(zones, x, y);
    }

    public static int NearestZone(IReadOnlyList<RectI> zones, double x, double y)
    {
        int best = -1; double bestD = double.MaxValue;
        for (int i = 0; i < zones.Count; i++)
        {
            var z = zones[i];
            double dx = Math.Max(Math.Max(z.Left - x, 0), x - z.Right);
            double dy = Math.Max(Math.Max(z.Top - y, 0), y - z.Bottom);
            double d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    /// <summary>
    /// Zone voisine dans une direction, tous moniteurs confondus. Priorité : recouvrement sur l'axe
    /// perpendiculaire, puis distance de bord à bord, puis recouvrement le plus large, puis écart des centres.
    /// Renvoie null s'il n'y a rien dans cette direction (pas de bouclage).
    /// </summary>
    public static ZoneRef? Neighbor(IReadOnlyList<ZoneRef> all, RectI current, Direction dir)
    {
        ZoneRef? best = null;
        (int, long, long, double) bestScore = default;
        foreach (var z in all)
        {
            var r = z.Rect;
            if (r.NearlyEquals(current, 0)) continue;
            bool ahead = dir switch
            {
                Direction.Right => r.CenterX > current.CenterX + 0.5 && r.Right > current.Right,
                Direction.Left => r.CenterX < current.CenterX - 0.5 && r.Left < current.Left,
                Direction.Down => r.CenterY > current.CenterY + 0.5 && r.Bottom > current.Bottom,
                _ => r.CenterY < current.CenterY - 0.5 && r.Top < current.Top,
            };
            if (!ahead) continue;
            bool horizontal = dir is Direction.Left or Direction.Right;
            long overlap = horizontal
                ? Math.Min(r.Bottom, current.Bottom) - Math.Max(r.Top, current.Top)
                : Math.Min(r.Right, current.Right) - Math.Max(r.Left, current.Left);
            long edge = dir switch
            {
                Direction.Right => r.Left - current.Right,
                Direction.Left => current.Left - r.Right,
                Direction.Down => r.Top - current.Bottom,
                _ => current.Top - r.Bottom,
            };
            edge = Math.Max(0, edge);
            double perp = horizontal ? Math.Abs(r.CenterY - current.CenterY) : Math.Abs(r.CenterX - current.CenterX);
            var score = (overlap > 0 ? 0 : 1, edge, -Math.Max(0, overlap), perp);
            if (best is null || score.CompareTo(bestScore) < 0) { best = z; bestScore = score; }
        }
        return best;
    }

    /// <summary>Indices des zones couvertes par la boîte englobant deux zones (étirement sur plusieurs zones).</summary>
    public static IReadOnlyList<int> SpanZones(IReadOnlyList<RectI> zones, int anchor, int current)
    {
        if (anchor < 0 || current < 0) return current >= 0 ? [current] : [];
        var box = zones[anchor].Union(zones[current]);
        var list = new List<int>();
        for (int i = 0; i < zones.Count; i++)
            if (box.Intersect(zones[i]).Area * 2 > zones[i].Area) list.Add(i);
        return list;
    }

    public static RectI UnionOf(IReadOnlyList<RectI> zones, IEnumerable<int> indices)
    {
        RectI u = default;
        foreach (var i in indices)
            if (i >= 0 && i < zones.Count) u = u.Union(zones[i]);
        return u;
    }
}
