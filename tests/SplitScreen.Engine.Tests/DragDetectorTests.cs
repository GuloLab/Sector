using SplitScreen.Core;

namespace SplitScreen.Engine.Tests;

public class DragDetectorTests
{
    private static readonly RectI Win = new(100, 100, 500, 400);

    [Fact]
    public void Drag_starts_when_the_window_moves_with_the_button_held_and_ends_on_release()
    {
        var d = new DragDetector();
        Assert.False(d.Moved(1, Win, 300, 110)); // bouton relâché : déplacée par l'application ou le clavier
        d.Press(300, 110);
        Assert.False(d.Moved(1, Win, 301, 110)); // simple clic
        Assert.True(d.Moved(1, Win, 330, 120));
        Assert.False(d.Moved(1, Win, 360, 120)); // un seul début
        Assert.Equal(1, d.Release());
        Assert.Equal(0, d.Release());
    }

    [Fact]
    public void Another_window_moving_meanwhile_is_not_a_drag()
    {
        var d = new DragDetector();
        d.Press(900, 900);
        Assert.False(d.Moved(1, Win, 930, 900));
        Assert.Equal(0, d.Release());
    }
}
