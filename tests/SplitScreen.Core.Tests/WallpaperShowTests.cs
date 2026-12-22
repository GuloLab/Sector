using SplitScreen.Core;
using Xunit;

namespace SplitScreen.Core.Tests;

public class WallpaperShowTests
{
    private static readonly TimeZoneInfo Paris = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");
    private static DateTimeOffset Utc(string t) => DateTimeOffset.Parse(t + "Z", System.Globalization.CultureInfo.InvariantCulture);
    private static WallpaperSlot Slot(string id, double w = 1920, double h = 1080) => new(id, new(0, 0, w, h));
    private static List<WallpaperFile> Pool(int n) => Enumerable.Range(1, n).Select(i => new WallpaperFile($@"C:\p\{i:d3}.jpg", new DateTime(2026, 1, 1).AddDays(i % 7))).ToList();

    /// <summary>Un diaporama en marche ; le hasard est une suite connue.</summary>
    private sealed class Player(WallpaperSurface s, List<WallpaperFile> pool, params WallpaperSlot[] slots)
    {
        private readonly Dictionary<string, WallpaperCursor> _cursors = new();
        private int _seed;
        public Dictionary<string, string> Current = new();
        public Func<string, (int, int)?> Size = _ => (3000, 2000);
        public string[] Next()
        {
            foreach (var (k, v) in WallpaperShow.Next(s, slots, Current, pool, _cursors, f => Size(f), () => ++_seed)) Current[k] = v;
            return slots.Select(x => Current.GetValueOrDefault(x.Id) is { } f ? Path.GetFileNameWithoutExtension(f.Replace('\\', '/')) : "").ToArray();
        }
    }

    private static WallpaperSurface Folder(WallpaperOrder order) => new() { Source = WallpaperSource.Folder, Slideshow = new() { Order = order } };

    [Fact]
    public void Aleatoire_SansRepetitionAvantEpuisement()
    {
        var p = new Player(Folder(WallpaperOrder.Random), Pool(50), Slot("A"));
        var first = Enumerable.Range(0, 50).Select(_ => p.Next()[0]).ToList();
        Assert.Equal(50, first.Distinct().Count());
        Assert.NotEqual(first.Order(), first);
        var second = Enumerable.Range(0, 49).Select(_ => p.Next()[0]).ToList();
        Assert.Equal(49, second.Distinct().Count());
        Assert.NotEqual(first[^1], second[0]);      // pas deux fois de suite la même au changement de tour
        Assert.NotEqual(first.Take(49), second);    // autre mélange
    }

    [Fact]
    public void PlusieursEcrans_ImagesDifferentes_MemeQuandIlYEnAPeu()
    {
        var p = new Player(Folder(WallpaperOrder.Name), Pool(3), Slot("A"), Slot("B"), Slot("C"));
        Assert.Equal(["001", "002", "003"], p.Next());
        Assert.Equal(["002", "003", "001"], p.Next());
        Assert.Equal(["003", "001", "002"], p.Next());
        Assert.Equal(["001", "001"], new Player(Folder(WallpaperOrder.Random), Pool(1), Slot("A"), Slot("B")).Next());
        Assert.Equal(["", ""], new Player(Folder(WallpaperOrder.Random), [], Slot("A"), Slot("B")).Next());
    }

    [Fact]
    public void OrientationEtLargeur()
    {
        var s = Folder(WallpaperOrder.Name);
        s.Slideshow.MinWidth = 1000;
        // 1 trop petite, paires en hauteur, impaires en largeur, 5 illisible
        var p = new Player(s, Pool(8), Slot("L"), Slot("P", 1080, 1920))
        {
            Size = f => int.Parse(f[^7..^4]) switch { 1 => (800, 600), 5 => null, var n when n % 2 == 0 => (2000, 3000), _ => (3000, 2000) },
        };
        Assert.Equal(["003", "002"], p.Next());
        Assert.Equal(["007", "004"], p.Next());
        Assert.Equal(["003", "006"], p.Next());
        var only = new Player(Folder(WallpaperOrder.Name), Pool(2), Slot("P", 1080, 1920)); // aucune en hauteur : mieux vaut une autre que rien
        Assert.Equal(["001"], only.Next());
    }

    [Fact]
    public void Ordres_ListeNomDate()
    {
        var list = new WallpaperSurface { Files = [@"C:\z.jpg", @"C:\a.jpg", @"C:\m.jpg"], Slideshow = new() { Order = WallpaperOrder.Name } };
        var pool = list.Files.Select((f, i) => new WallpaperFile(f, new DateTime(2026, 1, 1 + i))).ToList();
        string Three(Player p) => string.Concat(Enumerable.Range(0, 3).Select(_ => p.Next()[0]).Select(f => f[^1]));
        Assert.Equal("zam", Three(new(list, pool, Slot("A"))));
        Assert.Equal("amz", Three(new(Folder(WallpaperOrder.Name), pool, Slot("A"))));
        Assert.Equal("maz", Three(new(Folder(WallpaperOrder.Date), pool, Slot("A")))); // la plus récente d'abord
        var started = new Player(Folder(WallpaperOrder.Name), pool, Slot("A")) { Current = { ["A"] = @"C:\m.jpg" } };
        Assert.Equal("z", started.Next()[0][^1..]);                                    // reprend après l'image affichée
    }

    [Fact]
    public void Appartenance()
    {
        var s = new WallpaperSurface { Source = WallpaperSource.Folder, Subfolders = false };
        var root = Path.Combine(Path.GetTempPath(), "photos");
        Assert.True(WallpaperShow.Belongs(s, Path.Combine(root, "a.jpg"), root));
        Assert.False(WallpaperShow.Belongs(s, Path.Combine(root, "b", "a.jpg"), root));
        s.Subfolders = true;
        Assert.True(WallpaperShow.Belongs(s, Path.Combine(root, "b", "a.jpg"), root));
        Assert.False(WallpaperShow.Belongs(s, Path.Combine(root + "2", "a.jpg"), root));
        Assert.False(WallpaperShow.Belongs(new() { Files = ["x.jpg"] }, "y.jpg", root));
    }

    [Theory]
    [InlineData("2026-01-05T12:00", "00:00", "2026-01-05T23:00")]  // minuit à Paris
    [InlineData("2026-01-05T23:00", "00:00", "2026-01-06T23:00")]  // pile à l'heure : le lendemain
    [InlineData("2026-03-28T12:00", "02:30", "2026-03-29T01:30")]  // heure sautée : 3 h 30 d'été
    [InlineData("2026-10-24T12:00", "02:30", "2026-10-25T00:30")]  // heure doublée : la première fois…
    [InlineData("2026-10-25T00:30", "02:30", "2026-10-26T01:30")]  // … et pas la seconde
    public void HeureFixe(string since, string at, string due) =>
        Assert.Equal(Utc(due), WallpaperShow.Due(new() { At = at }, Utc(since), Paris));

    [Fact]
    public void Intervalle() => Assert.Equal(Utc("2026-03-29T01:10"), WallpaperShow.Due(new() { Minutes = 20 }, Utc("2026-03-29T00:50"), Paris));

    private static WallpaperTrigger When(WallpaperWhen w, string value, string profile) => new() { When = w, Value = value, Profile = profile };

    [Fact]
    public void Declencheurs_LePremierLEmporte()
    {
        WallpaperTrigger[] all = [When(WallpaperWhen.Workspace, "Dev", "a"), When(WallpaperWhen.Time, "22:00-06:00", "b"), When(WallpaperWhen.Theme, "Dark", "c"), When(WallpaperWhen.Displays, "X|Y", "d")];
        WallpaperMoment At(string time, bool dark = false, string displays = "X", string? space = null) => new(displays, dark, TimeOnly.Parse(time), space);
        Assert.Null(WallpaperShow.Choose(all, At("12:00")));
        Assert.Equal("b", WallpaperShow.Choose(all, At("23:30", dark: true)));
        Assert.Equal("b", WallpaperShow.Choose(all, At("05:59")));
        Assert.Equal("c", WallpaperShow.Choose(all, At("06:00", dark: true, displays: "X|Y")));
        Assert.Equal("d", WallpaperShow.Choose(all, At("06:00", displays: "X|Y")));
        Assert.Equal("a", WallpaperShow.Choose(all, At("23:30", space: "dev")));
        Assert.Equal(WallpaperShow.Signature(all, At("12:00")), WallpaperShow.Signature(all, At("13:00")));
        Assert.NotEqual(WallpaperShow.Signature(all, At("21:59")), WallpaperShow.Signature(all, At("22:00")));
        Assert.Equal(Utc("2026-01-05T21:00"), WallpaperShow.NextBoundary(all, Utc("2026-01-05T12:00"), Paris));
        Assert.Null(WallpaperShow.NextBoundary(all.Skip(2), Utc("2026-01-05T12:00"), Paris));
    }

    [Fact]
    public void Configuration_LesNouveauxReglagesSontBornes()
    {
        var r = ConfigStore.Parse("""
            { "version": 2, "wallpaper": { "nextHotkey": "nimporte", "profiles": [ { "name": "x", "hotkey": "Ctrl+Alt+F9", "surfaces": [ { "source": "Folder", "folders": ["C:\\a", "c:\\A", " "],
              "slideshow": { "minutes": 0, "at": "25:00", "minWidth": -1 }, "framing": { "zoom": 9, "x": 500, "rotate": -90 }, "adjust": { "blur": 101, "darken": 100, "tint": "vert" } } ] } ],
              "triggers": [ { "when": "Time", "value": "08:00-20:00", "profile": "x" }, { "when": "Time", "value": "8h", "profile": "x" }, { "when": "Theme", "value": "Dark", "profile": "absent" } ] } }
            """);
        var w = r.Config.Wallpaper;
        var s = w.Profiles[0].Surfaces[0];
        Assert.Equal((null, "Ctrl+Alt+F9"), (w.NextHotkey, w.Profiles[0].Hotkey));
        Assert.Single(s.Folders);
        Assert.Equal((1, "", 0), (s.Slideshow.Minutes, s.Slideshow.At, s.Slideshow.MinWidth));
        Assert.Equal((100, 100, 270), (s.Framing.Zoom, s.Framing.X, s.Framing.Rotate));
        Assert.Equal((100, 80, new WallpaperAdjust().Tint), (s.Adjust.Blur, s.Adjust.Darken, s.Adjust.Tint));
        Assert.Single(w.Triggers);
        Assert.Equal(2, r.Warnings.Count);
    }

    [Fact]
    public void Import_DonneeNonFiable()
    {
        var p = new WallpaperProfile { Name = " Nuit ", Hotkey = "Ctrl+Alt+F9", Surfaces = { new() { Files = [@"C:\a.jpg", @"\\pirate\part\b.jpg", "//pirate/b.jpg", @"\\?\UNC\pirate\c.jpg", "http://x/d.jpg", "e.jpg"], Folders = [@"\\pirate\part", @"D:\Photos"], Adjust = new() { Blur = 40 } } } };
        var back = WallpaperLogic.Import(WallpaperLogic.Export(p))!;
        Assert.Equal(("Nuit", null), (back.Name, back.Hotkey));
        Assert.Equal([@"C:\a.jpg"], back.Surfaces[0].Files);
        Assert.Equal([@"D:\Photos"], back.Surfaces[0].Folders);
        Assert.Equal(40, back.Surfaces[0].Adjust.Blur);
        Assert.DoesNotContain("F9", WallpaperLogic.Export(p));
        foreach (var bad in new[] { "", "null", "[]", "{}", """{"surfaces":[]}""", """{"surfaces":[null]}""", """{"surfaces":[{"fit":"Explose"}]}""", new string(' ', 1_000_001) })
            Assert.Null(WallpaperLogic.Import(bad));
        var clean = WallpaperLogic.Import("""{"name":null,"surfaces":[{"files":null,"slideshow":null,"adjust":{"blur":-5}}]}""")!;
        Assert.Equal(("1", 0), (clean.Name, clean.Surfaces[0].Adjust.Blur));
        Assert.Equal("Nuit 3", WallpaperLogic.FreeName(new() { Profiles = { new() { Name = "nuit" }, new() { Name = "Nuit 2" } } }, "Nuit"));
    }

    // ── Géométrie et couleurs ──

    [Fact]
    public void ImageParZone_MargeComprise()
    {
        RectI[] zones = [new(-2552, 8, -1284, 1392), new(-1276, 8, -8, 1392)]; // écran en coordonnées négatives
        var screen = new WallpaperScreen("G", new(-2560, 0, 0, 1440), 96, Zones: zones);
        var s = new WallpaperSurface { PerZone = true, Monitors = ["G", "D"], Files = ["1", "2", "3"] };
        var profile = new WallpaperProfile { Surfaces = { s } };
        Assert.All(WallpaperLogic.Slots(profile, [screen]), x => Assert.True(WallpaperLogic.Rotates(x.Surface, x.Slot)));
        s.Files.RemoveAt(2);
        var plan = Assert.Single(WallpaperLogic.Plan(profile, [screen]));
        Assert.Equal([new(new(8, 8, 1268, 1384), "1"), new(new(1284, 8, 1268, 1384), "2")], plan.Cells);
        Assert.Equal((2560d, 1440d), (plan.CanvasWidth, plan.CanvasHeight));
        s.Files.RemoveAt(1);
        Assert.All(WallpaperLogic.Plan(profile, [screen])[0].Cells, c => Assert.Equal("1", c.File)); // en boucle
        Assert.Empty(WallpaperLogic.Plan(profile, [screen], (_, _) => null));
    }

    [Theory]
    [InlineData(WallpaperFit.Fill)]
    [InlineData(WallpaperFit.Fit)]
    [InlineData(WallpaperFit.Stretch)]
    public void Pivotee_RemplitOuTientEncore(WallpaperFit fit)
    {
        foreach (int angle in new[] { 0, 30, 90, 135, 270 })
        {
            var r = WallpaperLogic.Place(fit, 300, 200, 1920, 1080, new() { Rotate = angle });
            double a = angle * Math.PI / 180, cos = Math.Abs(Math.Cos(a)), sin = Math.Abs(Math.Sin(a));
            Assert.Equal((960, 540), (Math.Round(r.X + r.W / 2), Math.Round(r.Y + r.H / 2)));
            if (fit == WallpaperFit.Fill) Assert.True(r.W >= 1920 * cos + 1080 * sin - 0.01 && r.H >= 1920 * sin + 1080 * cos - 0.01);
            if (fit == WallpaperFit.Fit) Assert.True(r.W * cos + r.H * sin <= 1920.01 && r.W * sin + r.H * cos <= 1080.01);
            if (fit == WallpaperFit.Stretch && angle % 90 == 0) Assert.Equal(angle % 180 == 0 ? (1920, 1080) : (1080, 1920), (Math.Round(r.W), Math.Round(r.H)));
        }
    }

    [Fact]
    public void ZoomEtDecalage() =>
        Assert.Equal(new RectD(-960 + 192, -540 - 108, 3840, 2160), WallpaperLogic.Place(WallpaperFit.Fill, 1920, 1080, 1920, 1080, new() { Zoom = 200, X = 10, Y = -10 }));

    [Fact]
    public void MatriceDeCouleurs()
    {
        int On(int rgb, WallpaperAdjust a) => WallpaperLogic.Adjust(WallpaperLogic.Matrix(a), rgb);
        Assert.Null(WallpaperLogic.Matrix(new() { Blur = 50, Darken = 50 }));
        Assert.Equal(0x4C4C4C, On(0xFF0000, new() { Tone = WallpaperTone.Gray }));
        Assert.Equal(0x00FFFF, On(0xFF0000, new() { Tone = WallpaperTone.Invert }));
        Assert.Equal(0xFFFFEF, On(0xFFFFFF, new() { Tone = WallpaperTone.Sepia }));
        Assert.Equal(0x808080, On(0x808080, new() { Contrast = 100, Saturation = -100 }) & 0xFEFEFE);
        Assert.Equal(0xFFFFFF, On(0x204060, new() { Brightness = 100 }));
        Assert.Equal(0x3366CC, On(0xFFFFFF, new() { Tint = "#3366CC", TintStrength = 100 }));
        Assert.Equal(0x00FFFF, On(0xFF0000, new() { Tone = WallpaperTone.Invert, Contrast = 0 }));
    }

    [Fact]
    public void Flou_ProgressifEtBorne()
    {
        Assert.Equal(1920, WallpaperLogic.BlurWidth(0, 1920));
        Assert.Equal(24, WallpaperLogic.BlurWidth(100, 1920));
        Assert.True(WallpaperLogic.BlurWidth(10, 1920) > WallpaperLogic.BlurWidth(50, 1920));
    }

    [Fact]
    public void ChangerLeDiaporama_NeChangePasLeDessin()
    {
        var s = new WallpaperSurface { File = "a" };
        string Draw() => System.Text.Json.JsonSerializer.Serialize(WallpaperLogic.Plan(new() { Surfaces = { s } }, [new("A", new(0, 0, 100, 50), 96)]));
        var before = Draw();
        s.Slideshow.Minutes = 5;
        Assert.Equal(before, Draw());
        s.Framing.FlipX = true;
        Assert.NotEqual(before, Draw());
    }
}
