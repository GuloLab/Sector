using SplitScreen.Core;

namespace SplitScreen.Core.Tests;

public class NavigatorTests
{
    // Deux moniteurs côte à côte, chacun en 2×2 (sans marge) : A à gauche (0..1920), B à droite (1920..3840).
    private static readonly IReadOnlyList<RectI> A = ZoneCalculator.ToPixels(LayoutTemplates.Find("grid2x2")!, new RectI(0, 0, 1920, 1040), 0);
    private static readonly IReadOnlyList<RectI> B = ZoneCalculator.ToPixels(LayoutTemplates.Find("grid2x2")!, new RectI(1920, 0, 3840, 1040), 0);
    private static readonly List<ZoneRef> All =
        A.Select((r, i) => new ZoneRef("A", i, r)).Concat(B.Select((r, i) => new ZoneRef("B", i, r))).ToList();

    [Fact]
    public void Majority_zone_picks_largest_overlap()
    {
        Assert.Equal(1, ZoneNavigator.MajorityZone(A, new RectI(900, 10, 1800, 400)));
        Assert.Equal(3, ZoneNavigator.MajorityZone(A, new RectI(1000, 600, 1100, 700)));
    }

    [Fact]
    public void Majority_zone_falls_back_to_nearest_and_handles_empty()
    {
        Assert.Equal(2, ZoneNavigator.MajorityZone(A, new RectI(-500, 2000, -400, 2100)));
        Assert.Equal(-1, ZoneNavigator.MajorityZone([], new RectI(0, 0, 1, 1)));
    }

    [Fact]
    public void Zone_at_point_and_in_gap()
    {
        Assert.Equal(0, ZoneNavigator.ZoneAt(A, 10, 10));
        Assert.Equal(3, ZoneNavigator.ZoneAt(A, 1900, 1000));
        var gapped = ZoneCalculator.ToPixels(LayoutTemplates.Find("cols2")!, new RectI(0, 0, 1000, 500), 20);
        Assert.Equal(1, ZoneNavigator.ZoneAt(gapped, 505, 250)); // dans la marge, plus proche de la zone droite
    }

    [Theory]
    [InlineData("A", 0, Direction.Right, "A", 1)]
    [InlineData("A", 0, Direction.Down, "A", 2)]
    [InlineData("A", 1, Direction.Right, "B", 0)]
    [InlineData("A", 3, Direction.Right, "B", 2)]
    [InlineData("B", 0, Direction.Left, "A", 1)]
    [InlineData("B", 3, Direction.Up, "B", 1)]
    public void Neighbor_moves_across_zones_and_monitors(string mon, int zone, Direction dir, string expMon, int expZone)
    {
        var cur = All.Single(z => z.MonitorId == mon && z.Index == zone).Rect;
        var n = ZoneNavigator.Neighbor(All, cur, dir);
        Assert.NotNull(n);
        Assert.Equal(expMon, n!.Value.MonitorId);
        Assert.Equal(expZone, n.Value.Index);
    }

    [Theory]
    [InlineData("A", 0, Direction.Left)]
    [InlineData("A", 0, Direction.Up)]
    [InlineData("B", 3, Direction.Right)]
    [InlineData("B", 3, Direction.Down)]
    public void Neighbor_does_not_wrap(string mon, int zone, Direction dir)
    {
        var cur = All.Single(z => z.MonitorId == mon && z.Index == zone).Rect;
        Assert.Null(ZoneNavigator.Neighbor(All, cur, dir));
    }

    [Fact]
    public void Neighbor_without_overlap_picks_closest()
    {
        // Moniteur décalé vers le bas : aucune zone en recouvrement vertical, on prend la plus proche.
        var zones = new List<ZoneRef>
        {
            new("A", 0, new RectI(0, 0, 100, 100)),
            new("B", 0, new RectI(200, 300, 300, 400)),
            new("B", 1, new RectI(400, 300, 500, 400)),
        };
        var n = ZoneNavigator.Neighbor(zones, zones[0].Rect, Direction.Right);
        Assert.Equal(("B", 0), (n!.Value.MonitorId, n.Value.Index));
    }

    [Fact]
    public void Span_zones_covers_bounding_box()
    {
        Assert.Equal([0, 1], ZoneNavigator.SpanZones(A, 0, 1));
        Assert.Equal([0, 1, 2, 3], ZoneNavigator.SpanZones(A, 0, 3));
        Assert.Equal([2], ZoneNavigator.SpanZones(A, -1, 2));
        Assert.Empty(ZoneNavigator.SpanZones(A, 0, -1));
        Assert.Equal(new RectI(0, 0, 1920, 520), ZoneNavigator.UnionOf(A, [0, 1, 99]));
    }
}
