using SplitScreen.Core;

namespace SplitScreen.Engine;

/// <summary>
/// Déduit le début et la fin d'un glisser là où le système ne les signale pas (X11) : bouton de souris enfoncé sur la
/// fenêtre, pointeur déplacé, et position de la fenêtre qui change.
/// </summary>
internal sealed class DragDetector
{
    /// <summary>Déplacement minimal du pointeur : un simple clic peut faire bouger une fenêtre (bouton Agrandir).</summary>
    private const int MinMove = 3;
    /// <summary>Les bords se saisissent souvent un peu à l'extérieur de la fenêtre.</summary>
    private static readonly Thickness Grip = new(16, 16, 16, 16);

    private (int X, int Y)? _press;

    /// <summary>Fenêtre glissée (0 = aucune).</summary>
    public nint Window { get; private set; }
    public bool ButtonDown => _press is not null;

    public void Press(int x, int y) { _press ??= (x, y); }

    /// <summary>Bouton relâché : fenêtre dont le glisser se termine, sinon 0.</summary>
    public nint Release()
    {
        var w = Window;
        Window = 0;
        _press = null;
        return w;
    }

    public void Forget(nint window) { if (Window == window) Window = 0; }

    /// <summary>La fenêtre a bougé ; true si c'est le début d'un glisser.</summary>
    /// <param name="before">Son rectangle au moment où le bouton a été enfoncé.</param>
    public bool Moved(nint window, RectI before, int x, int y)
    {
        if (Window != 0 || _press is not var (px, py)) return false;
        if (Math.Abs(x - px) < MinMove && Math.Abs(y - py) < MinMove) return false;
        if (!before.Inflate(Grip).Contains(px, py)) return false;
        Window = window;
        return true;
    }
}
