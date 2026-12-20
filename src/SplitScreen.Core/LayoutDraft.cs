namespace SplitScreen.Core;

/// <summary>
/// Disposition en cours d'édition : couper, fusionner, déplacer un séparateur, annuler. Coordonnées normalisées (0..1) ;
/// les fenêtres d'édition (WinForms, Avalonia) ne font que le dessin et la souris.
/// </summary>
public sealed class LayoutDraft
{
    private const double MinSize = 0.05;
    private const double Snap = 0.01;
    private const double Eps = 1e-6;

    private readonly List<NormRect> _zones = new();
    private readonly Stack<List<NormRect>> _history = new();
    private (bool Vertical, double Value)? _edge;

    public IReadOnlyList<NormRect> Zones => _zones;

    /// <summary>Les zones ont changé : redessiner.</summary>
    public event Action? Changed;

    /// <summary>Un séparateur est en cours de déplacement.</summary>
    public bool DraggingEdge => _edge is not null;

    public void Load(IEnumerable<NormRect> zones)
    {
        _history.Clear();
        _edge = null;
        Replace(zones.ToList());
    }

    public void Undo() { if (_history.Count > 0) Replace(_history.Pop()); }

    /// <summary>Une seule zone.</summary>
    public void Reset() { Push(); Replace([new NormRect(0, 0, 1, 1)]); }

    public int ZoneAt(double x, double y) => _zones.FindIndex(z => x >= z.X && x < z.Right && y >= z.Y && y < z.Bottom);

    /// <summary>Séparateur interne sous le pointeur, aux tolérances près.</summary>
    public (bool Vertical, double Value)? EdgeAt(double x, double y, double tolX, double tolY)
    {
        foreach (var z in _zones)
        {
            if (y >= z.Y && y <= z.Bottom)
                foreach (var v in new[] { z.X, z.Right })
                    if (v > Eps && v < 1 - Eps && Math.Abs(x - v) <= tolX) return (true, v);
            if (x >= z.X && x <= z.Right)
                foreach (var v in new[] { z.Y, z.Bottom })
                    if (v > Eps && v < 1 - Eps && Math.Abs(y - v) <= tolY) return (false, v);
        }
        return null;
    }

    /// <summary>Coupe la zone sous le point ; false si l'un des morceaux serait trop petit.</summary>
    public bool Split(double x, double y, bool horizontal)
    {
        int i = ZoneAt(x, y);
        if (i < 0) return true;
        var z = _zones[i];
        double at = SnapValue(horizontal ? y : x), start = horizontal ? z.Y : z.X, end = horizontal ? z.Bottom : z.Right;
        if (at - start < MinSize - Eps || end - at < MinSize - Eps) return false;
        Push();
        _zones[i] = horizontal ? z with { H = at - z.Y } : z with { W = at - z.X };
        _zones.Insert(i + 1, horizontal ? new NormRect(z.X, at, z.W, z.Bottom - at) : new NormRect(at, z.Y, z.Right - at, z.H));
        Renumber();
        return true;
    }

    public void BeginEdge((bool Vertical, double Value) edge) { Push(); _edge = edge; }

    public void EndEdge() => _edge = null;

    /// <summary>Déplace le séparateur saisi ; sans effet si une zone bordée devenait trop petite.</summary>
    public void MoveEdge(double x, double y)
    {
        if (_edge is not var (vertical, from)) return;
        double to = SnapValue(vertical ? x : y);
        if (Math.Abs(to - from) < Eps || to <= Eps || to >= 1 - Eps) return;
        foreach (var z in _zones)
        {
            var (start, end) = vertical ? (z.X, z.Right) : (z.Y, z.Bottom);
            if (Math.Abs(start - from) < Eps && end - to < MinSize - Eps) return;
            if (Math.Abs(end - from) < Eps && to - start < MinSize - Eps) return;
        }
        for (int i = 0; i < _zones.Count; i++)
        {
            var z = _zones[i];
            if (vertical)
            {
                if (Math.Abs(z.X - from) < Eps) z = z with { X = to, W = z.Right - to };
                else if (Math.Abs(z.Right - from) < Eps) z = z with { W = to - z.X };
            }
            else
            {
                if (Math.Abs(z.Y - from) < Eps) z = z with { Y = to, H = z.Bottom - to };
                else if (Math.Abs(z.Bottom - from) < Eps) z = z with { H = to - z.Y };
            }
            _zones[i] = z;
        }
        _edge = (vertical, to);
        Changed?.Invoke();
    }

    /// <summary>Zone voisine partageant un côté entier (la fusion donne un rectangle), sinon -1.</summary>
    public int MergeCandidate(int i, Direction d)
    {
        var z = _zones[i];
        static bool Eq(double a, double b) => Math.Abs(a - b) < Eps;
        return _zones.FindIndex(o => !ReferenceEquals(o, z) && d switch
        {
            Direction.Left => Eq(o.Right, z.X) && Eq(o.Y, z.Y) && Eq(o.H, z.H),
            Direction.Right => Eq(o.X, z.Right) && Eq(o.Y, z.Y) && Eq(o.H, z.H),
            Direction.Up => Eq(o.Bottom, z.Y) && Eq(o.X, z.X) && Eq(o.W, z.W),
            _ => Eq(o.Y, z.Bottom) && Eq(o.X, z.X) && Eq(o.W, z.W),
        });
    }

    public void Merge(int i, int j)
    {
        if (j < 0) return;
        Push();
        var a = _zones[i];
        var b = _zones[j];
        double l = Math.Min(a.X, b.X), t = Math.Min(a.Y, b.Y), r = Math.Max(a.Right, b.Right), btm = Math.Max(a.Bottom, b.Bottom);
        _zones[Math.Min(i, j)] = new NormRect(l, t, r - l, btm - t);
        _zones.RemoveAt(Math.Max(i, j));
        Renumber();
    }

    private static double SnapValue(double v) => Math.Round(v / Snap) * Snap;

    private void Push() => _history.Push(_zones.ToList());

    /// <summary>Numérotation en ordre de lecture (haut → bas, gauche → droite).</summary>
    private void Renumber() => Replace(_zones.OrderBy(z => Math.Round(z.Y, 4)).ThenBy(z => Math.Round(z.X, 4)).ToList());

    private void Replace(List<NormRect> zones)
    {
        _zones.Clear();
        _zones.AddRange(zones);
        Changed?.Invoke();
    }
}
