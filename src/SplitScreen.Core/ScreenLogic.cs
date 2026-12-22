namespace SplitScreen.Core;

/// <summary>Bande réservée au bord du bureau par un panneau X11 (_NET_WM_STRUT_PARTIAL), en pixels du bureau entier.</summary>
public readonly record struct Strut(int Left, int Right, int Top, int Bottom,
    int LeftStart, int LeftEnd, int RightStart, int RightEnd, int TopStart, int TopEnd, int BottomStart, int BottomEnd)
{
    /// <summary>
    /// Écran privé des bandes qui le touchent. _NET_WORKAREA ne suffit pas : c'est un seul rectangle pour tous les écrans.
    /// </summary>
    public static RectI WorkArea(RectI screen, int rootWidth, int rootHeight, IEnumerable<Strut> struts)
    {
        var w = screen;
        foreach (var s in struts)
        {
            bool row = s.LeftStart < screen.Bottom && s.LeftEnd >= screen.Top;
            if (s.Left > screen.Left && s.Left < screen.Right && row) w = w with { Left = Math.Max(w.Left, s.Left) };
            row = s.RightStart < screen.Bottom && s.RightEnd >= screen.Top;
            int right = rootWidth - s.Right;
            if (s.Right > 0 && right < screen.Right && right > screen.Left && row) w = w with { Right = Math.Min(w.Right, right) };
            bool column = s.TopStart < screen.Right && s.TopEnd >= screen.Left;
            if (s.Top > screen.Top && s.Top < screen.Bottom && column) w = w with { Top = Math.Max(w.Top, s.Top) };
            column = s.BottomStart < screen.Right && s.BottomEnd >= screen.Left;
            int bottom = rootHeight - s.Bottom;
            if (s.Bottom > 0 && bottom < screen.Bottom && bottom > screen.Top && column) w = w with { Bottom = Math.Min(w.Bottom, bottom) };
        }
        return w.IsEmpty ? screen : w;
    }
}

public static class Edid
{
    /// <summary>« DEL41A8 » : fabricant (3 lettres) et modèle lus dans l'EDID ; vide s'il est absent ou invalide.</summary>
    public static string Model(ReadOnlySpan<byte> edid)
    {
        if (edid.Length < 12 || edid[0] != 0 || edid[1] != 0xFF || edid[7] != 0) return "";
        int m = edid[8] << 8 | edid[9];
        Span<char> name = [(char)('@' + (m >> 10 & 31)), (char)('@' + (m >> 5 & 31)), (char)('@' + (m & 31))];
        foreach (var c in name) if (c is < 'A' or > 'Z') return "";
        return $"{name}{edid[11]:X2}{edid[10]:X2}";
    }

    /// <summary>Taille de l'image en millimètres (l'EDID la donne au centimètre) ; (0, 0) si elle est absente.</summary>
    public static (int Width, int Height) SizeMm(ReadOnlySpan<byte> edid) =>
        Model(edid).Length == 0 || edid.Length < 23 || edid[21] == 0 || edid[22] == 0 ? (0, 0) : (edid[21] * 10, edid[22] * 10);
}
