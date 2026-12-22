using SplitScreen.Core;
using Xunit;

namespace SplitScreen.Core.Tests;

public class WallpaperTests
{
    // Trois écrans côte à côte, le principal au milieu et le premier en coordonnées négatives.
    private static readonly WallpaperScreen Main = new("P", new(0, 0, 3440, 1440), 96, 800, 335);
    private static readonly WallpaperScreen Left = new("G", new(-2560, 0, 0, 1440), 96, 600, 340);
    private static readonly WallpaperScreen Right = new("D", new(3440, 0, 6000, 1440), 96, 600, 340);
    private static readonly WallpaperScreen[] Three = [Main, Left, Right];

    private static WallpaperProfile Profile(params WallpaperSurface[] s) => new() { Name = "1", Surfaces = s.ToList() };
    private static void Near(double expected, double actual) => Assert.InRange(actual, expected - 0.01, expected + 0.01);

    [Theory]
    [InlineData(WallpaperFit.Fill, 0, -320, 1920, 1920)]
    [InlineData(WallpaperFit.Fit, 320, 0, 1280, 1280)]
    [InlineData(WallpaperFit.Stretch, 0, 0, 1920, 1280)]
    [InlineData(WallpaperFit.Center, 460, 140, 1000, 1000)]
    [InlineData(WallpaperFit.Tile, 0, 0, 1000, 1000)]
    public void Ajustement_ImageCarreeSurEcranLarge(WallpaperFit fit, double x, double y, double w, double h) =>
        Assert.Equal(new RectD(x, y, w, h), WallpaperLogic.Place(fit, 1000, 1000, 1920, 1280));

    [Fact]
    public void Etendue_SansCompensation_SuitExactementLesPixels()
    {
        var plans = WallpaperLogic.Plan(Profile(new WallpaperSurface { Monitors = ["G", "P", "D"] }), Three);
        Assert.All(plans, p => Assert.Equal((8560, 1440), (p.CanvasWidth, p.CanvasHeight)));
        Assert.Equal(new RectD(0, 0, 2560, 1440), plans.Single(p => p.MonitorId == "G").View);
        Assert.Equal(new RectD(2560, 0, 3440, 1440), plans.Single(p => p.MonitorId == "P").View);
        Assert.Equal(new RectD(6000, 0, 2560, 1440), plans.Single(p => p.MonitorId == "D").View);
    }

    [Fact]
    public void Etendue_HauteursEtOrientationsDifferentes()
    {
        var portrait = new WallpaperScreen("V", new(3440, -200, 4490, 1480), 144);
        var (w, h, views) = WallpaperLogic.Canvas([Main, portrait], physical: false, bezelMm: 0);
        Assert.Equal((4490, 1680), (w, h));
        Assert.Equal(new RectD(0, 200, 3440, 1440), views[0]);
        Assert.Equal(new RectD(3440, 0, 1050, 1680), views[1]);
    }

    [Fact]
    public void Etendue_LesBordsEcartentLesEcrans()
    {
        var (w, _, views) = WallpaperLogic.Canvas(Three, physical: false, bezelMm: 10);
        double bezel = 10 * 3440 / 800.0; // en pixels de l'écran principal
        Near(8560 + 2 * bezel, w);
        Near(2560 + bezel, views[0].X);
        Near(0, views[1].X);
        Near(6000 + 2 * bezel, views[2].X);
    }

    [Fact]
    public void Etendue_TailleReelle_AligneLeMilieuDuBordCommun()
    {
        // Même taille réelle, deux fois plus de pixels : la même part de l'image.
        var a = new WallpaperScreen("A", new(0, 0, 1920, 1080), 96, 600, 340);
        var b = new WallpaperScreen("B", new(1920, 0, 5760, 2160), 192, 600, 340);
        var (w, _, views) = WallpaperLogic.Canvas([a, b], physical: true, bezelMm: 0);
        Near(3840, w);
        Near(1920, views[1].W);
        Near(1080, views[1].H);
        Near(540 - 540 / 2.0, views[1].Y - views[0].Y); // milieu du bord commun : y = 540 chez les deux
        // Taille inconnue : retour aux pixels.
        Assert.Equal(5760, WallpaperLogic.Canvas([a with { MmWidth = 0 }, b], physical: true, bezelMm: 0).Width);
    }

    [Fact]
    public void Etendue_EcranPivote_EchangeLesCotesDeLEdid()
    {
        var a = new WallpaperScreen("A", new(0, 0, 1920, 1080), 96, 600, 340);
        var pivoted = new WallpaperScreen("B", new(1920, 0, 3000, 1920), 96, 600, 340);
        Near(1080 * (340 / 1080.0) / (600 / 1920.0), WallpaperLogic.Canvas([a, pivoted], physical: true, bezelMm: 0).Views[1].W);
    }

    [Fact]
    public void Etendue_EcransQuiNeSeTouchentPas()
    {
        var plans = WallpaperLogic.Plan(Profile(new WallpaperSurface { Monitors = ["G", "D"] }), Three);
        Assert.Equal(new RectD(6000, 0, 2560, 1440), plans.Single(p => p.MonitorId == "D").View);
    }

    [Fact]
    public void Surface_PropreAEcran_AvantCelleDesAutres()
    {
        var plans = WallpaperLogic.Plan(Profile(new WallpaperSurface { File = "autres" }, new WallpaperSurface { Monitors = ["G", "absent"], File = "gauche" }), Three);
        Assert.Equal(["autres", "gauche", "autres"], plans.Select(p => p.Cells[0].File));
        Assert.All(plans, p => Assert.Equal((p.Width, p.Height), (p.CanvasWidth, p.CanvasHeight))); // chacun séparément
        Assert.Empty(WallpaperLogic.Plan(Profile(), Three));
    }

    [Fact]
    public void Affecter_EtendrePuisSeparerPuisTous()
    {
        string[] all = ["G", "P", "D"];
        var p = Profile(new WallpaperSurface { File = "a" }, new WallpaperSurface { Monitors = ["absent"], File = "z" });
        WallpaperLogic.Assign(p, ["G", "P"], all, new() { File = "b" }, extend: true);
        Assert.Equal(["G", "P"], WallpaperLogic.SurfaceOf(p, "P")!.Monitors);
        Assert.Equal("a", WallpaperLogic.SurfaceOf(p, "D")!.File);
        WallpaperLogic.Assign(p, ["G"], all, new() { File = "c" }, extend: false);
        Assert.Equal(["P"], WallpaperLogic.SurfaceOf(p, "P")!.Monitors);
        Assert.Equal("c", WallpaperLogic.SurfaceOf(p, "G")!.File);
        WallpaperLogic.Assign(p, all, all, new() { File = "d" }, extend: false);
        Assert.Equal("d", WallpaperLogic.SurfaceOf(p, "nouveau")!.File); // vaut aussi pour un écran à venir
        Assert.Equal("z", WallpaperLogic.SurfaceOf(p, "absent")!.File);  // un écran débranché garde son réglage
        Assert.Equal(2, p.Surfaces.Count);
    }

    [Fact]
    public void ProfilDeDepart_ReprendLeFondActuel()
    {
        var p = WallpaperLogic.FromCurrent([("P", "a.jpg"), ("G", "a.jpg"), ("D", "b.jpg")], WallpaperFit.Fit, span: false, 0x336699);
        Assert.Equal(["a.jpg", "a.jpg", "b.jpg"], new[] { "P", "G", "D" }.Select(id => WallpaperLogic.SurfaceOf(p, id)!.File));
        Assert.Equal("#336699", p.Surfaces[0].BackdropColors.From);
        Assert.Equal(["P", "G"], WallpaperLogic.SurfaceOf(WallpaperLogic.FromCurrent([("P", "a"), ("G", "a")], WallpaperFit.Fill, span: true, 0), "G")!.Monitors);
        Assert.Equal(WallpaperSource.Color, WallpaperLogic.FromCurrent([("P", "")], WallpaperFit.Fill, false, 0).Surfaces[0].Source);
    }

    [Fact]
    public void CouleurDominante_IgnoreLeTransparentEtLesMinorites()
    {
        int[] pixels = [.. Enumerable.Repeat(unchecked((int)0xFF204060), 60), .. Enumerable.Repeat(unchecked((int)0xFFFF0000), 40), .. Enumerable.Repeat(0x00FFFFFF, 100)];
        Assert.Equal(0x204060, WallpaperLogic.Dominant(pixels));
        Assert.Equal(0, WallpaperLogic.Dominant([]));
    }

    [Fact]
    public void Configuration_BorneeEtSansDoublon()
    {
        var r = ConfigStore.Parse("""
            { "version": 2, "gap": 33, "wallpaper": { "enabled": true, "profiles": [ { "name": "x", "surfaces": [
              { "monitors": ["A", "A"], "bezelMm": 9999, "colors": { "from": "rouge", "to": "#abcdef", "angle": -90 } },
              { "monitors": ["A"] }, { "monitors": [] }, { "monitors": [] } ] }, { "name": "X" } ] } }
            """);
        var p = Assert.Single(r.Config.Wallpaper.Profiles);
        Assert.Equal(33, r.Config.Gap);
        Assert.NotEmpty(r.Warnings);
        Assert.Equal(2, p.Surfaces.Count);
        Assert.Equal(["A"], p.Surfaces[0].Monitors);
        Assert.Equal(200, p.Surfaces[0].BezelMm);
        Assert.Equal((new WallpaperColors().From, "#abcdef", 270), (p.Surfaces[0].Colors.From, p.Surfaces[0].Colors.To, p.Surfaces[0].Colors.Angle));
    }

    [Fact]
    public void Configuration_AllerRetour_EtAncienneVersion()
    {
        Assert.False(ConfigStore.Parse("""{ "version": 2, "gap": 5 }""").Config.Wallpaper.Enabled);
        var cfg = new AppConfig { Wallpaper = new() { Enabled = true, ActiveProfile = "1", Profiles = { Profile(new WallpaperSurface { Monitors = ["G"], File = @"C:\é.jpg", Fit = WallpaperFit.Tile }) } } };
        var back = ConfigStore.Parse(ConfigStore.Serialize(cfg));
        Assert.Empty(back.Warnings);
        Assert.Equal((@"C:\é.jpg", WallpaperFit.Tile), (back.Config.Wallpaper.Active()!.Surfaces[0].File, back.Config.Wallpaper.Active()!.Surfaces[0].Fit));
    }

    [Fact]
    public void Edid_TailleEnMillimetres()
    {
        var edid = new byte[128];
        new byte[] { 0, 255, 255, 255, 255, 255, 255, 0, 0x4C, 0x2D, 0x11, 0x71 }.CopyTo(edid, 0);
        Assert.Equal((0, 0), Edid.SizeMm(edid));
        (edid[21], edid[22]) = (80, 33);
        Assert.Equal((800, 330), Edid.SizeMm(edid));
        Assert.Equal((0, 0), Edid.SizeMm([]));
    }

    [Fact]
    public void Pages_FondsDEcranSeulementSiLaPlateformeLePermet()
    {
        Assert.Contains("wallpaper", MainPages.Order(true));
        Assert.DoesNotContain("wallpaper", MainPages.Order(false));
        Assert.DoesNotContain(MainPages.SearchEntries(HostOs.Linux), e => e.Page == "wallpaper");
        Assert.All(MainPages.SearchEntries(HostOs.Windows), e => Assert.Contains(e.Page, MainPages.Order(true)));
    }
}
