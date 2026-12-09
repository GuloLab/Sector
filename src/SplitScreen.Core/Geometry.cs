using System.Text.Json.Serialization;

namespace SplitScreen.Core;

/// <summary>Rectangle entier en pixels physiques (bords exclusifs à droite et en bas, comme Win32).</summary>
public readonly record struct RectI(int Left, int Top, int Right, int Bottom)
{
    [JsonIgnore] public int Width => Right - Left;
    [JsonIgnore] public int Height => Bottom - Top;
    [JsonIgnore] public bool IsEmpty => Width <= 0 || Height <= 0;
    [JsonIgnore] public double CenterX => (Left + Right) / 2.0;
    [JsonIgnore] public double CenterY => (Top + Bottom) / 2.0;
    [JsonIgnore] public long Area => IsEmpty ? 0 : (long)Width * Height;

    public static RectI FromXYWH(int x, int y, int w, int h) => new(x, y, x + w, y + h);

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

    public RectI Intersect(RectI o)
    {
        var r = new RectI(Math.Max(Left, o.Left), Math.Max(Top, o.Top), Math.Min(Right, o.Right), Math.Min(Bottom, o.Bottom));
        return r.IsEmpty ? default : r;
    }

    public RectI Union(RectI o) =>
        IsEmpty ? o : o.IsEmpty ? this :
        new(Math.Min(Left, o.Left), Math.Min(Top, o.Top), Math.Max(Right, o.Right), Math.Max(Bottom, o.Bottom));

    public bool Intersects(RectI o) => !Intersect(o).IsEmpty;

    /// <summary>Agrandit chaque côté de la marge donnée (valeurs positives = vers l'extérieur).</summary>
    public RectI Inflate(Thickness t) => new(Left - t.Left, Top - t.Top, Right + t.Right, Bottom + t.Bottom);

    public RectI Offset(int dx, int dy) => new(Left + dx, Top + dy, Right + dx, Bottom + dy);

    /// <summary>Égalité à une tolérance près (en pixels) sur chaque bord.</summary>
    public bool NearlyEquals(RectI o, int tolerance = 1) =>
        Math.Abs(Left - o.Left) <= tolerance && Math.Abs(Top - o.Top) <= tolerance &&
        Math.Abs(Right - o.Right) <= tolerance && Math.Abs(Bottom - o.Bottom) <= tolerance;

    public override string ToString() => $"[{Left},{Top} {Width}x{Height}]";
}

/// <summary>Épaisseurs par côté (marges invisibles d'une fenêtre, par exemple).</summary>
public readonly record struct Thickness(int Left, int Top, int Right, int Bottom)
{
    public static Thickness Between(RectI outer, RectI inner) =>
        new(inner.Left - outer.Left, inner.Top - outer.Top, outer.Right - inner.Right, outer.Bottom - inner.Bottom);

    public Thickness ClampNonNegative() => new(Math.Max(0, Left), Math.Max(0, Top), Math.Max(0, Right), Math.Max(0, Bottom));

    public bool IsWithin(int max) => Left <= max && Top <= max && Right <= max && Bottom <= max;
}

public enum Direction { Left, Up, Right, Down }
