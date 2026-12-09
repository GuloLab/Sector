using SplitScreen.Core;

namespace SplitScreen.Core.Tests;

public class GeometryTests
{
    [Fact]
    public void Rect_basics()
    {
        var r = RectI.FromXYWH(10, 20, 100, 50);
        Assert.Equal(new RectI(10, 20, 110, 70), r);
        Assert.Equal(100, r.Width);
        Assert.Equal(50, r.Height);
        Assert.Equal(5000, r.Area);
        Assert.Equal(60, r.CenterX);
        Assert.Equal(45, r.CenterY);
        Assert.True(r.Contains(10, 20));
        Assert.False(r.Contains(110, 20));
        Assert.Equal("[10,20 100x50]", r.ToString());
    }

    [Fact]
    public void Intersect_union_inflate_offset()
    {
        var a = new RectI(0, 0, 100, 100);
        var b = new RectI(50, 50, 150, 150);
        Assert.Equal(new RectI(50, 50, 100, 100), a.Intersect(b));
        Assert.True(a.Intersects(b));
        Assert.Equal(default, a.Intersect(new RectI(200, 200, 300, 300)));
        Assert.Equal(0, default(RectI).Area);
        Assert.Equal(new RectI(0, 0, 150, 150), a.Union(b));
        Assert.Equal(a, default(RectI).Union(a));
        Assert.Equal(a, a.Union(default));
        Assert.Equal(new RectI(-7, 0, 107, 107), a.Inflate(new Thickness(7, 0, 7, 7)));
        Assert.Equal(new RectI(5, -5, 105, 95), a.Offset(5, -5));
    }

    [Fact]
    public void NearlyEquals_respects_tolerance()
    {
        var a = new RectI(0, 0, 100, 100);
        Assert.True(a.NearlyEquals(new RectI(1, -1, 101, 99)));
        Assert.False(a.NearlyEquals(new RectI(2, 0, 100, 100)));
        Assert.False(a.NearlyEquals(new RectI(1, 0, 100, 100), 0));
    }

    [Fact]
    public void Thickness_between_and_clamp()
    {
        var outer = new RectI(-8, -8, 1928, 1048);
        var inner = new RectI(0, 0, 1920, 1040);
        var t = Thickness.Between(outer, inner);
        Assert.Equal(new Thickness(8, 8, 8, 8), t);
        Assert.True(t.IsWithin(8));
        Assert.False(t.IsWithin(7));
        Assert.Equal(new Thickness(0, 2, 0, 3), new Thickness(-1, 2, -5, 3).ClampNonNegative());
    }
}

public class LayoutTests
{
    private static readonly RectI Work = new(0, 0, 1920, 1040);

    [Fact]
    public void Templates_are_valid_and_unique()
    {
        Assert.All(LayoutTemplates.All, l => Assert.Empty(l.Validate()));
        Assert.Equal(LayoutTemplates.All.Count, LayoutTemplates.All.Select(l => l.Id).Distinct().Count());
        Assert.True(LayoutTemplates.Full.IsFull);
        Assert.False(LayoutTemplates.Find("grid2x2")!.IsFull);
        Assert.Null(LayoutTemplates.Find("nope"));
        Assert.True(new LayoutDefinition("x", "x", []).IsFull);
    }

    [Fact]
    public void Validate_detects_errors()
    {
        var bad = new LayoutDefinition("b", "b",
        [
            new NormRect(0, 0, 0.6, 1), new NormRect(0.5, 0, 0.5, 1), new NormRect(0, 0, 0, 1), new NormRect(0.9, 0.9, 0.5, 0.5),
        ]);
        var errors = bad.Validate();
        Assert.Contains(errors, e => e.Contains("chevauchent"));
        Assert.Contains(errors, e => e.Contains("vide"));
        Assert.Contains(errors, e => e.Contains("hors limites"));
        Assert.Contains("aucune zone", new LayoutDefinition("e", "e", []).Validate());
    }

    [Fact]
    public void Grid_2x2_without_gap_tiles_exactly()
    {
        var z = ZoneCalculator.ToPixels(LayoutTemplates.Find("grid2x2")!, Work, 0);
        Assert.Equal(new RectI(0, 0, 960, 520), z[0]);
        Assert.Equal(new RectI(960, 0, 1920, 520), z[1]);
        Assert.Equal(new RectI(0, 520, 960, 1040), z[2]);
        Assert.Equal(new RectI(960, 520, 1920, 1040), z[3]);
    }

    [Fact]
    public void Gaps_are_uniform_inside_and_outside()
    {
        var z = ZoneCalculator.ToPixels(LayoutTemplates.Find("cols2")!, Work, 10);
        Assert.Equal(new RectI(10, 10, 955, 1030), z[0]);
        Assert.Equal(new RectI(965, 10, 1910, 1030), z[1]);
        Assert.Equal(10, z[1].Left - z[0].Right);
    }

    [Fact]
    public void Odd_gap_and_thirds_share_edges()
    {
        var z = ZoneCalculator.ToPixels(LayoutTemplates.Find("cols3")!, new RectI(100, 0, 1101, 500), 5);
        Assert.Equal(5, z[1].Left - z[0].Right);
        Assert.Equal(5, z[2].Left - z[1].Right);
        Assert.Equal(105, z[0].Left);
        Assert.Equal(1096, z[2].Right);
    }

    [Fact]
    public void Huge_gap_never_produces_empty_zone()
    {
        var z = ZoneCalculator.ToPixels(LayoutTemplates.Find("grid2x2")!, new RectI(0, 0, 100, 100), 500);
        Assert.All(z, r => Assert.False(r.IsEmpty));
    }

    [Fact]
    public void Scale_gap_by_dpi()
    {
        Assert.Equal(8, ZoneCalculator.ScaleGap(8, 96));
        Assert.Equal(12, ZoneCalculator.ScaleGap(8, 144));
        Assert.Equal(10, ZoneCalculator.ScaleGap(8, 120));
    }

    [Fact]
    public void Other_templates_build()
    {
        Assert.Equal(2, LayoutTemplates.Rows("r", "r", 2).Zones.Count);
        Assert.Equal(6, LayoutTemplates.Grid("g", "g", 3, 2).Zones.Count);
        var r = LayoutTemplates.All.First(l => l.Id == "main-stack").Zones[0];
        Assert.Equal(0.6, r.Right, 6);
        Assert.Equal(1, r.Bottom, 6);
    }
}
